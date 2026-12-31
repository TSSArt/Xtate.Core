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
///     to: it keeps no list of the state machines, and from the start of the host it resumes only the trees the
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

	private const int NotResumedEventId = 15610;

	private const int ResumeStoppedEventId = 15611;

	private const int ReadTreesFailedEventId = 15612;

	private const int KeptAfterCheckPointFailureEventId = 15613;

	private const int InAnotherHostEventId = 15614;

	private const int LeftoverRemovedEventId = 15615;

	/// <summary>
	///     A read that keeps failing is repeated each second; it is said at the first failure, and then once in this many.
	/// </summary>
	private const int FailureRecordEveryAttempts = 60;

	/// <summary>
	///     How many unfinished trees are resumed at a time: the others wait only while so many are slow, and the storage
	///     is not flooded.
	/// </summary>
	internal const int MaxResumes = 16;

	/// <summary>How long the host waits before it reads the trees of the directory again after a failure.</summary>
	private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromSeconds(1);

	/// <summary>
	///     The kept roots this host claims and that are in no tree yet: what they keep is being read. The value completes
	///     when the claim is given back, or its tree has it.
	/// </summary>
	private readonly ConcurrentDictionary<SessionId, TaskCompletionSource> _claimed = new();

	private readonly ConcurrentDictionary<SessionId, Lazy<Task>> _resumes = new();

	/// <summary>
	///     Cancelled when the host stops or is suspended: it reads no trees from the directory any more. The unfinished ones
	///     not resumed yet stay suspended for another host, or the one that starts next. Each start has its own.
	/// </summary>
	private CancellationTokenSource? _readTrees;

	private SuspendRegistration _suspended;

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	public required StateMachineTreeCollection StateMachineTreeCollection { private get; [SetByIoC] init; }

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	public required ISuspendedEventScheduler SuspendedEventScheduler { private get; [SetByIoC] init; }

	public required IHostSuspendSignal HostSuspendSignal { private get; [SetByIoC] init; }

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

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
	///     until they are in memory. It goes on for as long as the directory names such trees and the host runs: another
	///     host may leave its trees later. A tree that cannot be resumed stays suspended, and an event for one of its state
	///     machines tries again. From now on the trees this host loses to another one are suspended, too.
	/// </summary>
	public override ValueTask ResumeAll()
	{
		var readTrees = new CancellationTokenSource();
		_readTrees = readTrees;
		_suspended = HostSuspendSignal.Register(() => readTrees.Cancel());

		ResumeUnfinishedTrees(readTrees.Token).Forget(TaskMonitor);
		SuspendLostTrees(readTrees.Token).Forget(TaskMonitor);

		return default;
	}

	public override async ValueTask SuspendAll()
	{
		try
		{
			await base.SuspendAll().ConfigureAwait(false);
		}
		finally
		{
			// A root that was claimed and is still being read is not let into a tree any more: its claim is given back.
			await Task.WhenAll(_claimed.Values.Select(static claim => claim.Task)).ConfigureAwait(false);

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

					// It may have been a stale copy: the machine goes on in the other host then, and the caller has to know.
					await StateMachineDirectory.FindRoot(sessionId).ConfigureAwait(false);

					return;
				}
				catch (StateMachineSuspendedException) when (tree is { ClosedForIdleness: true }) { }
			}

			await tree.Ended.ConfigureAwait(false);
		}
	}

	/// <summary>The host stops: the unfinished trees not resumed yet are not resumed into it.</summary>
	public override async ValueTask DestroyAll(Exception? reason = null)
	{
		if (Interlocked.Exchange(ref _readTrees, value: null) is { } readTrees)
		{
			// Not disposed: the resume of the trees may still read its token.
			readTrees.Cancel();
			_suspended.Dispose();
		}

		await base.DestroyAll(reason).ConfigureAwait(false);
	}

#endregion

	/// <summary>
	///     A tree is taken from the directory only when it can be resumed at once: one that would wait here is left to the
	///     other hosts that share the directory.
	/// </summary>
	private async Task ResumeUnfinishedTrees(CancellationToken stopToken)
	{
		var places = new SemaphoreSlim(MaxResumes);
		var taken = 0;

		try
		{
			// The place of the tree that is read next: a read that fails leaves it to the next read.
			await places.WaitAsync(stopToken).ConfigureAwait(false);

			await ReadTrees(
				StateMachineDirectory.ReadUnfinishedTrees, async rootSessionId =>
														   {
															   taken++;
															   ResumeUnfinishedTree(rootSessionId, places, stopToken).Forget(TaskMonitor);

															   await places.WaitAsync(stopToken).ConfigureAwait(false);
														   }, stopToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
		{
			await Logger.Write(Level.Debug, ResumeStoppedEventId, $@"Host stopped: it resumes no unfinished tree any more. Taken: [{taken:@taken}].").ConfigureAwait(false);
		}
	}

	/// <summary>
	///     The state machines of a tree that another host has now leave the memory. They are suspended, not destroyed: they
	///     run no exit steps, and nothing they keep is removed.
	/// </summary>
	private async Task SuspendLostTrees(CancellationToken stopToken)
	{
		try
		{
			await ReadTrees(StateMachineDirectory.ReadLostTrees, SuspendLostTree, stopToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
		{
			// The state machines of the host are suspended or destroyed with it.
		}
	}

	private async ValueTask SuspendLostTree(SessionId rootSessionId)
	{
		if (StateMachineTreeCollection.Find(rootSessionId) is { } tree)
		{
			tree.RequestSuspend();

			await LogInAnotherHost(rootSessionId).ConfigureAwait(false);
		}
	}

	/// <summary>Reads the trees the directory names one by one. When it fails, it is read again until the host stops.</summary>
	private async ValueTask ReadTrees(Func<IAsyncEnumerable<SessionId>> read, Func<SessionId, ValueTask> take, CancellationToken stopToken)
	{
		var failures = 0;

		while (true)
		{
			try
			{
				await foreach (var rootSessionId in read().WithCancellation(stopToken).ConfigureAwait(false))
				{
					stopToken.ThrowIfCancellationRequested();

					failures = 0;

					await take(rootSessionId).ConfigureAwait(false);
				}

				return;
			}
			catch (Exception ex) when (!stopToken.IsCancellationRequested)
			{
				failures++;

				if ((failures == 1 || failures % FailureRecordEveryAttempts == 0) && Logger.IsEnabled(Level.Error))
				{
					await Logger.Write(
									Level.Error, ReadTreesFailedEventId,
									$@"Error on reading trees from the directory. They are read again. Read: [{read.Method.Name:@read}], Failures: [{failures:@failures}].", ex)
								.ConfigureAwait(false);
				}
			}

			await Task.Delay(ReadRetryDelay, TimeProvider, stopToken).ConfigureAwait(false);
		}
	}

	private async Task ResumeUnfinishedTree(SessionId rootSessionId, SemaphoreSlim places, CancellationToken stopToken)
	{
		try
		{
			// The tree may have left this host a moment ago: the directory names it before its previous stay is over.
			await WaitForPreviousStay(rootSessionId).ConfigureAwait(false);

			stopToken.ThrowIfCancellationRequested();

			await ResumeRoot(rootSessionId).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// The tree stays suspended: an event for one of its state machines tries again. A failed resume is reported
			// where it failed (StartResumedRoot); what is refused is only noted here.
			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, NotResumedEventId, $@"Unfinished tree is not resumed by this host. RootSessionId: [{rootSessionId:@rootSessionId}].", ex)
							.ConfigureAwait(false);
			}
		}
		finally
		{
			places.Release();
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
		// The host may be just finding out that nothing is kept of a root of this session, and then tells the directory so:
		// that must not come after the claim of the new root. How the resume ended is recorded where it ran.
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
		await WaitForPreviousStay(stateMachineClass.SessionId).ConfigureAwait(false);

		return IsRoot(stateMachineClass) && stateMachineClass is ResumedStateMachine resumedRoot
			? await RunResumedRoot(resumedRoot).ConfigureAwait(false)
			: await base.Run(stateMachineClass, securityContext).ConfigureAwait(false);
	}

	/// <summary>Waits until the tree the session belongs to ended. One whose machine is in memory is not waited for.</summary>
	private async ValueTask WaitForPreviousStay(SessionId sessionId)
	{
		while (!IsInMemory(sessionId) && StateMachineTreeCollection.Find(sessionId) is { } previousStay)
		{
			await previousStay.Ended.ConfigureAwait(false);
		}
	}

	/// <summary>
	///     The tree is claimed before anything the root keeps is read: another host that wants it meanwhile learns where it
	///     is, and does not meet a storage that is open here. The claim is given back when the start fails before the root
	///     is in its tree; from then on the tree tells how the start ended (<see cref="Cleanup" />).
	/// </summary>
	/// <exception cref="EventRefusedException">The host is being suspended: it claims nothing.</exception>
	private async ValueTask<StateMachineResult> RunResumedRoot(ResumedStateMachine resumedRoot)
	{
		var sessionId = resumedRoot.SessionId;
		var claim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		if (!_claimed.TryAdd(sessionId, claim))
		{
			throw new InvalidOperationException(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
		}

		try
		{
			// Asked after the session is taken: a start that was first is either there or in its tree already.
			if (StateMachineTreeCollection.Find(sessionId) is not null)
			{
				throw new InvalidOperationException(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
			}

			// Asked after the session is taken too: the suspend of the host waits for what is taken (SuspendAll).
			if (HostSuspendSignal.IsSuspendRequested)
			{
				throw new EventRefusedException(Resources.Exception_HostIsBeingSuspended);
			}

			await StateMachineDirectory.Claim(sessionId, sessionId).ConfigureAwait(false);

			SecurityContext? securityContext;

			try
			{
				securityContext = await InThisHost(Restore(resumedRoot)).ConfigureAwait(false);

				if (securityContext is not null)
				{
					if (Logger.IsEnabled(Level.Debug))
					{
						await Logger.Write(
										Level.Debug, PermissionsRestoredEventId,
										$@"State machine is resumed with the permissions it keeps. SessionId: [{sessionId:@sessionId}], Permissions: [{securityContext.Permissions:@permissions}].")
									.ConfigureAwait(false);
					}

					return await base.Run(resumedRoot, securityContext).ConfigureAwait(false);
				}
			}
			catch when (_claimed.TryGetValue(sessionId, out var held) && held == claim)
			{
				await StateMachineDirectory.ResumeFailed(sessionId, nothingKept: false).ConfigureAwait(false);

				throw;
			}

			// The claim is given back already (Forget).
			throw new PersistenceException(Resources.Exception_StateMachineIsNotKept);
		}
		finally
		{
			_claimed.TryRemove(new KeyValuePair<SessionId, TaskCompletionSource>(sessionId, claim));
			claim.TrySetResult();
		}
	}

	protected override async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		var sessionId = stateMachineClass.SessionId;
		var isNewRoot = IsRoot(stateMachineClass) && !IsResumed(stateMachineClass);
		var isKnown = true;

		// The machine is in its tree before it is built: what it is made of gets the tree of its session.
		var tree = await StateMachineTreeCollection.Enter(sessionId, (stateMachineClass as IInvokedStateMachine)?.ParentSessionId).ConfigureAwait(false);

		try
		{
			// A resumed root was claimed before it was read (RunResumedRoot); from now on its tree has the claim.
			if (IsRoot(stateMachineClass) && _claimed.TryRemove(sessionId, out var claim))
			{
				claim.TrySetResult();
			}
			else
			{
				isKnown = await StateMachineDirectory.Claim(tree.Root, sessionId).ConfigureAwait(false);
			}

			if (isNewRoot)
			{
				await TakePlace(sessionId, isKnown).ConfigureAwait(false);
			}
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
	///     A new state machine does not take the place, and the permissions, of one that is kept with its session: the claim
	///     is given back, and the kept one stays suspended as it was. What is kept with a session the directory did not know
	///     is no state machine: that one ended, and its storage was not removed, because it was away. It is removed now.
	/// </summary>
	/// <param name="sessionId">The session of the new root, which is claimed.</param>
	/// <param name="isKnown">Whether the directory knew the session before the claim.</param>
	/// <exception cref="InvalidOperationException">A state machine is kept with the session.</exception>
	private async ValueTask TakePlace(SessionId sessionId, bool isKnown)
	{
		try
		{
			if (!await InThisHost(KeptRoot.IsKept(sessionId)).ConfigureAwait(false))
			{
				return;
			}

			if (isKnown)
			{
				throw new InvalidOperationException(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
			}

			await KeptRoot.Discard(sessionId).ConfigureAwait(false);
		}
		catch
		{
			await (isKnown ? StateMachineDirectory.ResumeFailed(sessionId, nothingKept: false) : StateMachineDirectory.MachineEnded(sessionId)).ConfigureAwait(false);

			throw;
		}

		if (Logger.IsEnabled(Level.Info))
		{
			await Logger.Write(
							Level.Info, LeftoverRemovedEventId,
							$@"What an ended state machine left in the storage is removed: a new one starts with its session. SessionId: [{sessionId:@sessionId}].")
						.ConfigureAwait(false);
		}
	}

	/// <summary>
	///     The root may have ended without the directory knowing it: the host stopped between the removal of its storage and
	///     telling the directory. Or this host does not look where the root is kept. The directory decides what that means:
	///     only it knows whether another host may find the root.
	/// </summary>
	protected override async ValueTask Forget(SessionId sessionId)
	{
		await StateMachineDirectory.ResumeFailed(sessionId, nothingKept: true).ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Warning))
		{
			await Logger.Write(Level.Warning, NothingKeptEventId, $@"State machine is not resumed: this host finds nothing kept for it. SessionId: [{sessionId:@sessionId}].")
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
			throw ex.ToInAnotherHost();
		}
	}

	/// <summary>
	///     A resumed root that could not be started is still suspended: it keeps its storage and the events it handed
	///     over (<see cref="ResumeFailed" />). An invoked machine is resumed only by the invoke of its parent, which fails
	///     with it: nothing of it is kept. A root that is in no tree was not let into this host: the host is being
	///     suspended, the session is kept already or not at all, or the tree is in memory of another host
	///     (<see cref="IStateMachineDirectory.Claim" />). Nothing of it is touched. A machine whose check point could not
	///     be written leaves the memory with its whole tree, as a suspended one that did not finish its work: the storage
	///     holds the check point before, and it is resumed from there. When another host has the tree now, a machine whose
	///     write was refused did not end either.
	/// </summary>
	protected override ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		if (isStarted)
		{
			return exception switch
				   {
					   StateMachineSuspendedException                            => LeaveSuspended(stateMachineClass, exception),
					   not null when StorageLockedException.IsCauseOf(exception) => LeaveNotWritten(stateMachineClass, exception),
					   CheckPointFailedException                                 => LeaveNotWritten(stateMachineClass, exception),
					   _                                                         => LeaveEnded(stateMachineClass, exception, isStarted)
				   };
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
			await StateMachineTreeCollection.LeaveSuspended(sessionId, _ => StateMachineDirectory.ResumeFailed(sessionId, nothingKept: false)).ConfigureAwait(false);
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

	/// <summary>
	///     What the machine keeps is not written. The whole tree is suspended with it, and goes on after the resume: in
	///     this host, or in the one that has it now.
	/// </summary>
	private async ValueTask LeaveNotWritten(StateMachineClass stateMachineClass, Exception exception)
	{
		var sessionId = stateMachineClass.SessionId;

		StateMachineTreeCollection.Find(sessionId)?.RequestSuspend();

		if (StorageLockedException.IsCauseOf(exception))
		{
			await LogInAnotherHost(sessionId).ConfigureAwait(false);
		}
		else
		{
			await Logger.Write(
							Level.Warning, KeptAfterCheckPointFailureEventId,
							$@"State machine is stopped and kept: its check point is not written, it is resumed from the one before. SessionId: [{sessionId:@sessionId}].")
						.ConfigureAwait(false);
		}

		await LeaveSuspended(stateMachineClass, exception).ConfigureAwait(false);
	}

	private ValueTask LogInAnotherHost(SessionId sessionId) =>
		Logger.Write(
			Level.Warning, InAnotherHostEventId,
			$@"State machine is in another host now: it leaves the memory of this one, and nothing it keeps is written or removed here. SessionId: [{sessionId:@sessionId}].");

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
			catch (StateMachineInAnotherHostException)
			{
				// The other host resumed the machine with its delayed events.
				await LogInAnotherHost(sessionId).ConfigureAwait(false);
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
	/// <exception cref="StateMachineInAnotherHostException">
	///     Only the copy in this host ended, whatever its result: the machine goes on in another one.
	/// </exception>
	private async ValueTask LeaveEnded(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		var sessionId = stateMachineClass.SessionId;

		try
		{
			if (IsRoot(stateMachineClass))
			{
				await EndRestOfTree(sessionId, exception).ConfigureAwait(false);
			}

			await base.Cleanup(stateMachineClass, exception, isStarted).ConfigureAwait(false);

			try
			{
				await StorageManager.RemoveStorage(stateMachineClass).ConfigureAwait(false);
			}
			catch (StorageLockedException ex)
			{
				StateMachineTreeCollection.Find(sessionId)?.RequestSuspend();

				await LogInAnotherHost(sessionId).ConfigureAwait(false);

				throw ex.ToInAnotherHost();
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
		catch (Exception ex) when (ex is not StateMachineInAnotherHostException)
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
