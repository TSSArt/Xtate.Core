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

using System.Diagnostics;
using Xtate.Class;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>
///     Starts a persisted state machine, new or suspended (<see cref="ResumedStateMachine" />), only when it is asked
///     to: it keeps no list of the state machines, and at the start of the host it resumes only the trees the
///     directory names as unfinished (<see cref="ResumeAll" />). A machine is in its tree
///     (<see cref="StateMachineTreeCollection" />) from its start until its scope is gone.
///     <see cref="IStateMachineDirectory" /> is told before a machine starts, when it ended and when its tree left
///     the memory. When a machine is suspended, its delayed events go to <see cref="ISuspendedEventScheduler" />;
///     when it ended, they are dropped there and its storage is removed. A root keeps the permissions and
///     options it was started with (<see cref="KeptRoot" />): it is resumed with the same, whoever resumes it. A root
///     whose storage is locked, or that the directory does not let in, is in memory of another host
///     (<see cref="StateMachineInAnotherHostException" />).
///     <para>
///         Keeping the storage of a suspended machine follows <see cref="PersistedStateMachineScopeManager" />, which this
///         class does not derive from: that one keeps the list of the machines and resumes them all.
///     </para>
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineScopeManager : PersistedStateMachineScopeManagerBase, IOnDemandStateMachineScopeManager
{
	private const int TreeResumedEventId = 15601;

	private const int ResumeFailedEventId = 15602;

	private const int NothingKeptEventId = 15603;

	private const int PermissionsRestoredEventId = 15604;

	private const int TreeSuspendedEventId = 15605;

	private const int HandOverFailedEventId = 15606;

	private const int LeaveEndedFailedEventId = 15607;

	private const int LeaveEndedEventId = 15608;

	private const int ResumeLostRaceEventId = 15609;

	private const int NotResumedAtStartEventId = 15610;

	private const int ResumeAtStartStoppedEventId = 15611;

	/// <summary>
	///     How many trees are resumed at a time when the host starts: the others wait only while so many are slow, and
	///     the storage is not flooded.
	/// </summary>
	internal const int MaxResumesAtStart = 16;

	private readonly ConcurrentDictionary<SessionId, Lazy<Task>> _resumes = new();

	/// <summary>
	///     Cancelled when the host stops or is suspended: the trees not resumed yet at its start stay suspended for the host
	///     that starts next. Each start has its own.
	/// </summary>
	private CancellationTokenSource? _resumeAtStart;

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	public required StateMachineTreeCollection StateMachineTreeCollection { private get; [SetByIoC] init; }

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	public required ISuspendedEventScheduler SuspendedEventScheduler { private get; [SetByIoC] init; }

	public required ILogger<OnDemandStateMachineScopeManager> Logger { private get; [SetByIoC] init; }

#region Interface IOnDemandStateMachineScopeManager

	public async ValueTask<bool> ResumeTree(SessionId sessionId)
	{
		if (await StateMachineDirectory.FindRoot(sessionId).ConfigureAwait(false) is not { } rootSessionId)
		{
			return false;
		}

		await ResumeRoot(rootSessionId).ConfigureAwait(false);

		return true;
	}

	public async ValueTask<bool> ReturnDueEvent(SessionId sessionId, PersistedScheduledEvent scheduledEvent, CancellationToken token)
	{
		if (!await ResumeTree(sessionId).ConfigureAwait(false))
		{
			return false;
		}

		if (StateMachineTreeCollection.Find(sessionId) is not { } tree)
		{
			throw new EventRefusedException(Resources.Exception_StateMachineIsNotInMemory);
		}

		await tree.ReturnDueEvent(sessionId, scheduledEvent, token).ConfigureAwait(false);

		return true;
	}

	public ValueTask SuspendTree(SessionId sessionId) => StateMachineTreeCollection.SuspendTree(sessionId);

#endregion

#region Interface IPersistedStateMachineScopeManager

	/// <summary>
	///     Resumes the trees that did not finish their work (<see cref="IStateMachineDirectory" />) and does not wait
	///     until they are in memory. Only a directory that does not answer fails the start of the host: a tree that
	///     cannot be resumed stays suspended, and an event for one of its state machines tries again.
	/// </summary>
	public override async ValueTask ResumeAll()
	{
		var rootSessionIds = await StateMachineDirectory.GetUnfinishedTrees().ConfigureAwait(false);

		var resumeAtStart = new CancellationTokenSource();
		_resumeAtStart = resumeAtStart;

		ResumeTrees(rootSessionIds, resumeAtStart.Token).Forget(TaskMonitor);
	}

	public override async ValueTask SuspendAll()
	{
		StopResumeAtStart();

		try
		{
			await base.SuspendAll().ConfigureAwait(false);
		}
		finally
		{
			// A tree whose last machine left is not in the scopes any more, and the directory may not know yet.
			await StateMachineTreeCollection.WhenAllEnded().ConfigureAwait(false);
		}
	}

#endregion

#region Interface IStateMachineScopeManager

	/// <summary>
	///     A state machine that sleeps is resumed first: it ends as one in memory does, and nothing of it is kept. One
	///     whose tree is just suspending itself is waited for.
	/// </summary>
	/// <exception cref="EventRefusedException">The state machine sleeps, and the host is being suspended: it stays kept.</exception>
	/// <exception cref="StateMachineInAnotherHostException">The tree of the state machine is in memory of another host.</exception>
	public override async ValueTask Destroy(SessionId sessionId, Exception? reason = null)
	{
		while (true)
		{
			if (StateMachineTreeCollection.Find(sessionId) is null)
			{
				await ResumeTree(sessionId).ConfigureAwait(false);
			}

			// Found before the destroy: when the machine turns out to be suspended, its tree may be gone already.
			var tree = StateMachineTreeCollection.Find(sessionId);

			if (tree is not { ClosedForIdleness: true })
			{
				try
				{
					await base.Destroy(sessionId, reason).ConfigureAwait(false);

					return;
				}
				catch (StateMachineSuspendedException) when (tree is { ClosedForIdleness: true }) { }
			}

			await tree.Ended.ConfigureAwait(false);
		}
	}

	/// <summary>The host stops: the trees not resumed yet at its start are not resumed into it.</summary>
	public override async ValueTask DestroyAll(Exception? reason = null)
	{
		StopResumeAtStart();

		await base.DestroyAll(reason).ConfigureAwait(false);
	}

#endregion

	private void StopResumeAtStart()
	{
		// Not disposed: the resume at start may still read its token.
		Interlocked.Exchange(ref _resumeAtStart, value: null)?.Cancel();
	}

	private async Task ResumeTrees(IReadOnlyList<SessionId> rootSessionIds, CancellationToken stopToken)
	{
		var waiting = new ConcurrentQueue<SessionId>(rootSessionIds);

		await Task.WhenAll(from _ in Enumerable.Range(start: 0, Math.Min(MaxResumesAtStart, rootSessionIds.Count)) select ResumeWaitingTrees(waiting, stopToken)).ConfigureAwait(false);

		if (!waiting.IsEmpty)
		{
			await Logger.Write(
							Level.Debug, ResumeAtStartStoppedEventId,
							$@"Host stopped: the trees not resumed yet stay suspended. Trees: [{rootSessionIds.Count:@trees}], Taken: [{rootSessionIds.Count - waiting.Count:@taken}].")
						.ConfigureAwait(false);
		}
	}

	/// <summary>Resumes one waiting tree after another, until none waits or the host stops.</summary>
	private async Task ResumeWaitingTrees(ConcurrentQueue<SessionId> waiting, CancellationToken stopToken)
	{
		while (!stopToken.IsCancellationRequested && waiting.TryDequeue(out var rootSessionId))
		{
			try
			{
				await ResumeRoot(rootSessionId).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				// The tree stays suspended: an event for one of its state machines tries again. A failed resume is reported
				// where it failed (StartResumedRoot); what is refused is only noted here.
				if (Logger.IsEnabled(Level.Debug))
				{
					await Logger.Write(Level.Debug, NotResumedAtStartEventId, $@"Tree stays suspended: it is not resumed at start. RootSessionId: [{rootSessionId:@rootSessionId}].", ex)
								.ConfigureAwait(false);
				}
			}
		}
	}

	/// <summary>
	///     One resume of a root at a time: who asks while it is under way gets its outcome, and reads nothing of what the
	///     machine keeps.
	/// </summary>
	private async ValueTask ResumeRoot(SessionId rootSessionId)
	{
		var resume = _resumes.GetOrAdd(rootSessionId, sessionId => new Lazy<Task>(() => StartResumedRoot(sessionId).AsTask()));

		try
		{
			await resume.Value.ConfigureAwait(false);
		}
		finally
		{
			_resumes.TryRemove(new KeyValuePair<SessionId, Lazy<Task>>(rootSessionId, resume));
		}
	}

	private async ValueTask StartResumedRoot(SessionId rootSessionId)
	{
		if (IsInMemory(rootSessionId))
		{
			return;
		}

		// Its previous stay is still ending. A start waits for that end (Enter); who resumes for an event does not:
		// the end may wait for the one who sent the event.
		if (StateMachineTreeCollection.Find(rootSessionId) is not null)
		{
			throw new EventRefusedException(Resources.Exception_PreviousStayIsNotOver);
		}

		var started = Stopwatch.GetTimestamp();

		try
		{
			// It runs with the permissions it keeps (Run).
			await Run(new ResumedStateMachine(rootSessionId), SecurityContext.NoAccess).ConfigureAwait(false);

			if (Logger.IsEnabled(Level.Info))
			{
				var duration = ElapsedSince(started);

				await Logger.Write(Level.Info, TreeResumedEventId, $@"State machine is brought back to memory. RootSessionId: [{rootSessionId:@rootSessionId}], Duration: [{duration:@duration}].")
							.ConfigureAwait(false);
			}
		}
		catch (Exception ex)
		{
			// A session is started once: this start failed when one that did not come through here was first, and
			// that one resumes the machine.
			if (!IsInMemory(rootSessionId))
			{
				await LogResumeFailed(rootSessionId, ex).ConfigureAwait(false);

				throw;
			}

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, ResumeLostRaceEventId, $@"Another start of the state machine was first. RootSessionId: [{rootSessionId:@rootSessionId}].").ConfigureAwait(false);
			}
		}
	}

	/// <summary>
	///     The one record of a resume that failed, whatever the step: not let in, nothing kept, the storage, or the
	///     start.
	/// </summary>
	private async ValueTask LogResumeFailed(SessionId rootSessionId, Exception exception)
	{
		// Nothing kept is told by its own record (Forget).
		if (exception is PersistenceException && exception.Message == Resources.Exception_StateMachineIsNotKept)
		{
			return;
		}

		var level = exception is StateMachineInAnotherHostException ? Level.Warning : Level.Error;

		if (Logger.IsEnabled(level))
		{
			await Logger.Write(level, ResumeFailedEventId, $@"Error on resuming state machine. RootSessionId: [{rootSessionId:@rootSessionId}].", exception).ConfigureAwait(false);
		}
	}

	/// <summary>
	///     A root that is resumed runs with the permissions it was started with, not with those of whoever resumes it.
	///     An invoked machine gets those of the machine that invokes it.
	/// </summary>
	/// <exception cref="StateMachineInAnotherHostException">The storage of the session is locked by another host.</exception>
	/// <exception cref="PersistenceException">The root keeps nothing: it ended, or never was.</exception>
	protected override async ValueTask<StateMachineResult> Run(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		// The host may be just finding out that nothing is kept of a root of this session, and then tells the directory that it
		// ended: that must not come after the claim of the new root. How the resume ended is recorded where it ran.
		if (IsRoot(stateMachineClass) && !IsResumed(stateMachineClass) && _resumes.TryGetValue(stateMachineClass.SessionId, out var resume))
		{
			try
			{
				await resume.Value.ConfigureAwait(false);
			}
			catch
			{
				// The new root starts, or is refused, by what is kept now.
			}
		}

		// The previous stay of the session is waited for here, before the session is registered: an event
		// that comes meanwhile is refused and does not wait for this start, which waits for a tree that may wait for
		// the sender of the event. A machine of the session that is still here is not waited for: the start fails.
		while (!IsInMemory(stateMachineClass.SessionId) && StateMachineTreeCollection.Find(stateMachineClass.SessionId) is { } previousStay)
		{
			await previousStay.Ended.ConfigureAwait(false);
		}

		if (IsRoot(stateMachineClass) && stateMachineClass is ResumedStateMachine resumedRoot)
		{
			securityContext = await InThisHost(Restore(resumedRoot)).ConfigureAwait(false) ?? throw new PersistenceException(Resources.Exception_StateMachineIsNotKept);

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(
								Level.Debug, PermissionsRestoredEventId,
								$@"State machine is resumed with the permissions it keeps. SessionId: [{stateMachineClass.SessionId:@sessionId}], Permissions: [{securityContext.Permissions:@permissions}].")
							.ConfigureAwait(false);
			}
		}

		return await base.Run(stateMachineClass, securityContext).ConfigureAwait(false);
	}

	protected override async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		var sessionId = stateMachineClass.SessionId;

		// The machine is in its tree before it is built: what it is made of gets the tree of its session.
		var tree = await StateMachineTreeCollection.Enter(sessionId, (stateMachineClass as IInvokedStateMachine)?.ParentSessionId).ConfigureAwait(false);

		try
		{
			// Asked now that the previous stay of the session is over. A new state machine does not take the place, and the
			// permissions, of one that is kept with this session.
			if (IsRoot(stateMachineClass) && !IsResumed(stateMachineClass) && await InThisHost(KeptRoot.IsKept(sessionId)).ConfigureAwait(false))
			{
				throw new InvalidOperationException(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
			}

			await StateMachineDirectory.Claim(tree.Root, sessionId).ConfigureAwait(false);
		}
		catch when (IsRoot(stateMachineClass))
		{
			// The session is kept already, or its tree may be in memory of another host: here it never was, and nothing
			// of it is touched. An invoked machine is in a tree this host has: it failed to start as any other, and ends
			// (Cleanup).
			await StateMachineTreeCollection.LeaveEnded(sessionId, static _ => default).ConfigureAwait(false);

			throw;
		}

		// A root that is not kept is never suspended for being idle: it would not come back.
		if (IsRoot(stateMachineClass) && (IsResumed(stateMachineClass) || await TryKeep(serviceProvider, sessionId).ConfigureAwait(false)))
		{
			var suspendOnIdleTimeout = await serviceProvider.GetService<ISuspendOnIdleTimeout>().ConfigureAwait(false);

			tree.IdleTimeout = suspendOnIdleTimeout?.IdleTimeout ?? Timeout.InfiniteTimeSpan;
		}

		return await base.Start(serviceProvider, stateMachineClass).ConfigureAwait(false);
	}

	/// <summary>
	///     The directory may not know that the root ended: the host may have stopped between the removal of its storage and
	///     telling the directory. A root that is not kept may be in memory of another host, where no storage tells it: the
	///     directory does.
	/// </summary>
	/// <exception cref="StateMachineInAnotherHostException">The root is in memory of another host.</exception>
	protected override async ValueTask Forget(SessionId sessionId)
	{
		await StateMachineDirectory.FindRoot(sessionId).ConfigureAwait(false);

		await StateMachineDirectory.MachineEnded(sessionId).ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Warning))
		{
			await Logger.Write(Level.Warning, NothingKeptEventId, $@"State machine is not resumed and is removed from the directory: nothing is kept for it. SessionId: [{sessionId:@sessionId}].")
						.ConfigureAwait(false);
		}
	}

	/// <summary>
	///     A storage that does not give out what a root keeps says that the tree of the session is in memory of another
	///     host.
	/// </summary>
	/// <exception cref="StateMachineInAnotherHostException">The storage of the session is locked by another host.</exception>
	private static async ValueTask<T> InThisHost<T>(ValueTask<T> read)
	{
		try
		{
			return await read.ConfigureAwait(false);
		}
		catch (StorageLockedException ex)
		{
			throw new StateMachineInAnotherHostException(Resources.Exception_StateMachineIsInAnotherHost, ex.HostUri, ex);
		}
	}

	/// <summary>
	///     A resumed root that could not be started is still suspended: it keeps its storage and the events it handed
	///     over (<see cref="ResumeFailed" />). An invoked machine is resumed only by the invoke of its parent, which fails
	///     with it: nothing of it is kept. A root that is in no tree was not let into this host: the host is being
	///     suspended, the session is kept already or not at all, or the tree is in memory of another host
	///     (<see cref="IStateMachineDirectory.Claim" />). Nothing of it is touched.
	/// </summary>
	protected override ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		if (isStarted)
		{
			return exception is StateMachineSuspendedException ? LeaveSuspended(stateMachineClass, exception) : LeaveEnded(stateMachineClass, exception, isStarted);
		}

		if (StateMachineTreeCollection.Find(stateMachineClass.SessionId) is null)
		{
			return base.Cleanup(stateMachineClass, exception, isStarted);
		}

		return IsRoot(stateMachineClass) && IsResumed(stateMachineClass)
			? ResumeFailed(stateMachineClass, exception)
			: LeaveEnded(stateMachineClass, exception, isStarted);
	}

	/// <summary>
	///     The root was claimed. When it is the only machine of its tree, the directory is told that the tree is not here
	///     before its session is free for the next resume. Machines it invoked before it failed are suspended with it:
	///     the tree ends with the last of them, as a suspended one.
	/// </summary>
	private async ValueTask ResumeFailed(StateMachineClass stateMachineClass, Exception? exception)
	{
		var sessionId = stateMachineClass.SessionId;

		StateMachineTreeCollection.Find(sessionId)?.RequestSuspend();

		try
		{
			await base.Cleanup(stateMachineClass, exception, isStarted: false).ConfigureAwait(false);
		}
		finally
		{
			await StateMachineTreeCollection.LeaveSuspended(sessionId, _ => StateMachineDirectory.ResumeFailed(sessionId)).ConfigureAwait(false);
		}
	}

	/// <summary>A tree that ended with machines suspended is suspended; one whose machines all ended left nothing to tell.</summary>
	private async ValueTask TreeEnded(StateMachineTree endedTree)
	{
		if (endedTree.SuspendedSessions is not { Count: > 0 } suspendedSessions)
		{
			return;
		}

		await StateMachineDirectory.TreeSuspended(endedTree.Root, suspendedSessions, endedTree.ClosedForIdleness).ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Info))
		{
			var reason = endedTree.ClosedForIdleness ? @"idle" : @"host";

			await Logger.Write(
							Level.Info, TreeSuspendedEventId,
							$@"State machines left the memory suspended. RootSessionId: [{endedTree.Root:@rootSessionId}], Sessions: [{suspendedSessions.Count:@sessions}], Reason: [{reason:@reason}].")
						.ConfigureAwait(false);
		}
	}

	/// <summary>The machine stays suspended: its delayed events are given away, and its storage is kept.</summary>
	private async ValueTask LeaveSuspended(StateMachineClass stateMachineClass, Exception? exception)
	{
		var sessionId = stateMachineClass.SessionId;

		try
		{
			try
			{
				if (StateMachineTreeCollection.Find(sessionId) is { } tree)
				{
					await tree.HandOverDelayedEvents(sessionId).ConfigureAwait(false);
				}
			}
			catch (Exception ex)
			{
				// The exception goes into the result of the machine, often unread: its delayed events are not sent until something wakes it.
				if (Logger.IsEnabled(Level.Error))
				{
					await Logger.Write(
									Level.Error, HandOverFailedEventId,
									$@"Error on handing over delayed events of suspended state machine: they may be sent late, not at all, or twice after a resume. SessionId: [{sessionId:@sessionId}].",
									ex)
								.ConfigureAwait(false);
				}

				throw;
			}
			finally
			{
				await base.Cleanup(stateMachineClass, exception, isStarted: true).ConfigureAwait(false);
			}
		}
		finally
		{
			await StateMachineTreeCollection.LeaveSuspended(sessionId, TreeEnded).ConfigureAwait(false);
		}
	}

	/// <summary>The machine ended: nothing of it is kept, the directory forgets it, and its delayed events are dropped.</summary>
	private async ValueTask LeaveEnded(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		var sessionId = stateMachineClass.SessionId;

		try
		{
			await base.Cleanup(stateMachineClass, exception, isStarted).ConfigureAwait(false);

			try
			{
				await StorageManager.RemoveStorage(sessionId).ConfigureAwait(false);
			}
			finally
			{
				try
				{
					await StateMachineDirectory.MachineEnded(sessionId).ConfigureAwait(false);
				}
				finally
				{
					await SuspendedEventScheduler.MachineEnded(sessionId).ConfigureAwait(false);
				}
			}

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, LeaveEndedEventId, $@"State machine ended and its storage is removed. SessionId: [{sessionId:@sessionId}].").ConfigureAwait(false);
			}
		}
		catch (Exception ex)
		{
			// The exception goes into the result of the machine, often unread: the data may stay, and the session may stay taken.
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(Level.Error, LeaveEndedFailedEventId, $@"Error on removing data of ended state machine. SessionId: [{sessionId:@sessionId}].", ex).ConfigureAwait(false);
			}

			throw;
		}
		finally
		{
			await StateMachineTreeCollection.LeaveEnded(sessionId, TreeEnded).ConfigureAwait(false);
		}
	}
}
