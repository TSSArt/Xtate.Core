// Copyright © 2019-2026 Sergii Artemenko
//
// This file is part of the Xtate project. <https://xtate.net/>
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published
// by the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

/// <summary>
///     The host whose state machines are in memory only while they have work. Once it has started, it resumes the trees
///     that did not finish their work (<see cref="IStateMachineDirectory" />) and gives the delayed events that are due
///     (<see cref="ISuspendedEventScheduler" />) back to their state machines. The directory and the scheduler only keep
///     and answer: they know neither the host nor the scope manager, which stands between them and the host.
///     <para>
///         A due event resumes the tree of the state machine that sent it, and that machine sends it, as it would have been
///         without the hand-over. While the machine is not in memory yet, the host tries again after a second. The
///         scheduler is told only when the machine has the event: after a failure of the process in between it is sent
///         twice, never lost. An event that could not be given to its machine for another reason stays kept, and the host
///         that starts next sends it.
///     </para>
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineHost : PersistedStateMachineHost
{
	private const int ResumeFailedEventId = 15651;

	private const int SendFailedEventId = 15652;

	private const int MachineUnknownEventId = 15653;

	private const int RefusedEventId = 15654;

	private const int SentNotRemovedEventId = 15655;

	/// <summary>
	///     An event that is refused again and again is said at each try at Debug, and at Warning at this attempt and then
	///     once in this many.
	/// </summary>
	private const int RefusedWarningEveryAttempts = 60;

	private const int RefusedWarningFirstAttempt = 10;

	/// <summary>How long the host waits before it tries again to send an event whose state machine is not in memory yet.</summary>
	private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

	/// <summary>Not <c>ScopeManager</c>: that is the property of the base class PersistedStateMachineHost.</summary>
	public required IOnDemandStateMachineScopeManager OnDemandScopeManager { private get; [SetByIoC] init; }

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	public required ISuspendedEventScheduler SuspendedEventScheduler { private get; [SetByIoC] init; }

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required ILogger<OnDemandStateMachineHost> Logger { private get; [SetByIoC] init; }

	/// <summary>The start does not wait until the trees are in memory and the events are sent.</summary>
	protected override async ValueTask Start()
	{
		// Asked first: a directory that does not answer fails the start before anything runs.
		var rootSessionIds = await StateMachineDirectory.GetUnfinishedTrees().ConfigureAwait(false);

		await base.Start().ConfigureAwait(false);

		ResumeTrees(rootSessionIds).Forget(TaskMonitor);
		SendDueEvents().Forget(TaskMonitor);
	}

	private async Task ResumeTrees(IReadOnlyList<SessionId> rootSessionIds)
	{
		foreach (var rootSessionId in rootSessionIds)
		{
			try
			{
				await OnDemandScopeManager.ResumeTree(rootSessionId).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				// The tree stays suspended: an event for one of its state machines tries again. A failed resume is reported
				// where it failed (OnDemandStateMachineScopeManager); what is refused there is only noted here.
				if (Logger.IsEnabled(Level.Debug))
				{
					await Logger.Write(Level.Debug, ResumeFailedEventId, $@"Tree stays suspended: it is not resumed at start. RootSessionId: [{rootSessionId:@rootSessionId}].", ex)
								.ConfigureAwait(false);
				}
			}
		}
	}

	/// <summary>An event whose state machine does not take it yet does not hold up the others.</summary>
	private async Task SendDueEvents()
	{
		await foreach (var dueEvent in SuspendedEventScheduler.ReadDueEvents().ConfigureAwait(false))
		{
			SendDueEvent(dueEvent).Forget(TaskMonitor);
		}
	}

	private async Task SendDueEvent(DueEvent dueEvent)
	{
		try
		{
			await ReturnToStateMachine(dueEvent).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (dueEvent.Token.IsCancellationRequested)
		{
			// The event was cancelled, its state machine ended, or the host is suspended and leaves the event to the next one.
			return;
		}
		catch (Exception ex)
		{
			// The state machine does not have the event: the scheduler keeps it, and the host that starts next sends it.
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(
								Level.Error,
								SendFailedEventId,
								$@"Error on sending kept event. It is kept until the next start of a host. SessionId: [{dueEvent.SessionId:@sessionId}], SendId: [{dueEvent.Event.SendId:@sendId}], EventName: [{dueEvent.Event.Name:@eventName}], DueTime: [{dueEvent.Event.FireOn:@dueTime}].",
								ex)
							.ConfigureAwait(false);
			}

			return;
		}

		try
		{
			await SuspendedEventScheduler.CompleteEvent(dueEvent).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// The event is with its machine, but its removal is not written: it is sent again after the next start.
			if (Logger.IsEnabled(Level.Warning))
			{
				await Logger.Write(
								Level.Warning,
								SentNotRemovedEventId,
								$@"Kept event is sent but its removal is not written: it may be sent a second time after the next start. SessionId: [{dueEvent.SessionId:@sessionId}], SendId: [{dueEvent.Event.SendId:@sendId}].",
								ex)
							.ConfigureAwait(false);
			}
		}
	}

	/// <summary>
	///     Returns when the state machine that sent the event has it. The event of a machine the directory does not know is
	///     dropped, as if it had been sent: the machine ended.
	/// </summary>
	private async ValueTask ReturnToStateMachine(DueEvent dueEvent)
	{
		var attempts = 0;

		while (true)
		{
			dueEvent.Token.ThrowIfCancellationRequested();

			if (await StateMachineDirectory.FindRoot(dueEvent.SessionId).ConfigureAwait(false) is not { } rootSessionId)
			{
				if (Logger.IsEnabled(Level.Warning))
				{
					await Logger.Write(
									Level.Warning,
									MachineUnknownEventId,
									$@"Kept event is dropped: the directory does not know its state machine. SessionId: [{dueEvent.SessionId:@sessionId}], SendId: [{dueEvent.Event.SendId:@sendId}], EventName: [{dueEvent.Event.Name:@eventName}], DueTime: [{dueEvent.Event.FireOn:@dueTime}].")
								.ConfigureAwait(false);
				}

				return;
			}

			try
			{
				await OnDemandScopeManager.ReturnDueEvent(rootSessionId, dueEvent.SessionId, dueEvent.Event, dueEvent.Token).ConfigureAwait(false);

				return;
			}
			catch (EventRefusedException ex)
			{
				attempts++;

				var level = attempts == RefusedWarningFirstAttempt || (attempts > RefusedWarningFirstAttempt && attempts % RefusedWarningEveryAttempts == 0) ? Level.Warning : Level.Debug;

				if (Logger.IsEnabled(level))
				{
					await Logger.Write(
									level,
									RefusedEventId,
									$@"Kept event is refused by its state machine. It is tried again. SessionId: [{dueEvent.SessionId:@sessionId}], SendId: [{dueEvent.Event.SendId:@sendId}], Attempts: [{attempts:@attempts}], Reason: [{ex.Message:@reason}].")
								.ConfigureAwait(false);
				}
			}

			await Task.Delay(RetryDelay, TimeProvider, dueEvent.Token).ConfigureAwait(false);
		}
	}
}
