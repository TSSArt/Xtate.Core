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
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

/// <summary>
///     The host whose state machines are in memory only while they have work. Once it has started, its scope manager
///     resumes the trees that did not finish their work (<see cref="IStateMachineDirectory" />), and it gives the delayed
///     events that are due
///     (<see cref="ISuspendedEventScheduler" />) back to their state machines. The directory and the scheduler only keep
///     and answer: they know neither the host nor the scope manager, which stands between them and the host.
///     <para>
///         A due event resumes the tree of the state machine that sent it, and that machine sends it, as it would have
///         been
///         without the hand-over. While the machine is not in memory yet, the host tries again after a second. The
///         scheduler is told only when the machine has the event: after a failure of the process in between it is sent
///         twice, never lost. An event that could not be given to its machine for another reason stays kept, and the host
///         that starts next sends it.
///     </para>
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineHost : PersistedStateMachineHost
{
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

	/// <summary>
	///     Cancelled by the stop of the host: it reads no due event any more, and an event it is sending stays kept for the
	///     host that starts next. Each start has its own.
	/// </summary>
	private CancellationTokenSource? _stop;

	/// <summary>Not <c>ScopeManager</c>: that is the property of the base class PersistedStateMachineHost.</summary>
	public required IOnDemandStateMachineScopeManager OnDemandScopeManager { private get; [SetByIoC] init; }

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	public required ISuspendedEventScheduler SuspendedEventScheduler { private get; [SetByIoC] init; }

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required ILogger<OnDemandStateMachineHost> Logger { private get; [SetByIoC] init; }

	/// <summary>The start does not wait until the events are sent.</summary>
	protected override async ValueTask Start()
	{
		await base.Start().ConfigureAwait(false);

		var stop = new CancellationTokenSource();
		_stop = stop;

		SendDueEvents(stop.Token).Forget(TaskMonitor);
	}

	/// <summary>The host sends no due event from now on: the events it did not send stay kept for the host that starts next.</summary>
	protected override async ValueTask Stop()
	{
		if (Interlocked.Exchange(ref _stop, value: null) is { } stop)
		{
			// Not disposed: a send that is just starting may still link its token to it.
			stop.Cancel();
		}

		await base.Stop().ConfigureAwait(false);
	}

	/// <summary>An event whose state machine does not take it yet does not hold up the others.</summary>
	private async Task SendDueEvents(CancellationToken stopToken)
	{
		try
		{
			await foreach (var dueEvent in SuspendedEventScheduler.ReadDueEvents().WithCancellation(stopToken).ConfigureAwait(false))
			{
				SendDueEvent(dueEvent, stopToken).Forget(TaskMonitor);
			}
		}
		catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
		{
			// The host stopped.
		}
	}

	private async Task SendDueEvent(DueEvent dueEvent, CancellationToken stopToken)
	{
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(dueEvent.Token, stopToken);

		try
		{
			await ReturnToStateMachine(dueEvent, cancellation.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			// The event was cancelled, its state machine ended, or the host is suspended or stopped and leaves the event to
			// the next one.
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
	private async ValueTask ReturnToStateMachine(DueEvent dueEvent, CancellationToken token)
	{
		var attempts = 0;

		while (true)
		{
			token.ThrowIfCancellationRequested();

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
				await OnDemandScopeManager.ReturnDueEvent(rootSessionId, dueEvent.SessionId, dueEvent.Event, token).ConfigureAwait(false);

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

			await Task.Delay(RetryDelay, TimeProvider, token).ConfigureAwait(false);
		}
	}
}
