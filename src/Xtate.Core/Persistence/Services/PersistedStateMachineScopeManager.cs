// Copyright © 2019-2027 Sergii Artemenko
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

using Xtate.Class;
using Xtate.DataTypes;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>
///     Keeps every root state machine the host started until it ended, and resumes them all when the host starts. A root
///     keeps the permissions and options it was started with (<see cref="KeptRoot" />) and is resumed with the same.
/// </summary>
[InstantiatedByIoC]
public class PersistedStateMachineScopeManager : PersistedStateMachineScopeManagerBase, IAsyncInitialization
{
	private const int SessionIdKey = 3;

	private const int NotKeptEventId = 15401;

	private const int ResumeFailedEventId = 15402;

	private const int ResumedAllEventId = 15403;

	private const int CleanupFailedEventId = 15404;

	private const int ResumingEventId = 15405;

	private const int CleanupDoneEventId = 15406;

	private const int NewRootRefusedEventId = 15407;

	private const int UnregisteredRemovedEventId = 15408;

	private const int KeptAfterCheckPointFailureEventId = 15409;

	private const int IdleTimeoutUnusedEventId = 15410;

	private readonly AsyncInit<PersistedStateMachineScopeManager> _asyncInit = new(m => m.Init());

	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	/// <summary>
	///     The roots registered when the log was read that did not run yet. A root whose resume failed stays here: the next
	///     start of the host tries it again.
	/// </summary>
	private readonly ConcurrentDictionary<SessionId, bool> _notResumed = new();

	/// <summary>
	///     Whether a session is kept is not asked while a root that ended is removed: the question opens the storage of
	///     the session, and a file that is open is not removed. The session would stay kept for ever.
	/// </summary>
	private readonly SemaphoreSlim _removalLock = new(initialCount: 1, maxCount: 1);

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	public required ILogger<PersistedStateMachineScopeManager> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	/// <summary>
	///     Reads the log, which must be read before anything is appended to it, and resumes nothing: a resumed state machine
	///     asks for this scope manager, which would still be being created.
	/// </summary>
	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_asyncInit);

#endregion

	/// <summary>
	///     Resumes the roots that were registered when the log was read and do not run yet, and waits until each of them
	///     runs. A root that cannot be resumed fails the start of the host.
	/// </summary>
	public override async ValueTask ResumeAll()
	{
		var sessionIds = _notResumed.Keys.ToArray();

		var resumed = await Task.WhenAll(sessionIds.Select(Resume)).ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Info))
		{
			var count = resumed.Count(static isResumed => isResumed);

			await Logger.Write(Level.Info, ResumedAllEventId, $@"State machines of the host are resumed. Registered: [{sessionIds.Length:@registered}], Resumed: [{count:@resumed}].")
						.ConfigureAwait(false);
		}
	}

	/// <returns>Whether the state machine was resumed.</returns>
	private async Task<bool> Resume(SessionId sessionId)
	{
		try
		{
			var resumedRoot = new ResumedStateMachine(sessionId);

			await WaitForPreviousStay(sessionId).ConfigureAwait(false);

			if (await Restore(resumedRoot).ConfigureAwait(false) is not { } securityContext)
			{
				return false;
			}

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, ResumingEventId, $@"Resuming state machine. SessionId: [{sessionId:@sessionId}], Permissions: [{securityContext.Permissions:@permissions}].")
							.ConfigureAwait(false);
			}

			// What the root keeps is read above: base.Run takes it as it is.
			var stateMachineResult = await base.Run(resumedRoot, securityContext).ConfigureAwait(false);
			_notResumed.TryRemove(sessionId, out _);

			Observe(stateMachineResult.GetResult()).Forget(TaskMonitor);

			return true;
		}
		catch (Exception ex)
		{
			// The caller sees the first failure only, and not the session.
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(Level.Error, ResumeFailedEventId, $@"Error on resuming state machine. SessionId: [{sessionId:@sessionId}].", ex).ConfigureAwait(false);
			}

			throw;
		}
	}

	/// <summary>
	///     Nobody waits for the result of a resumed state machine, so it is observed here, and its end is not reported a
	///     second time: a suspend (when the host is suspended), a destroy and a failure are recorded where they happen,
	///     by the state machine host (<c>StateMachineRuntimeController</c> and <c>StateMachineScopeManager</c>).
	/// </summary>
	private static async ValueTask<DataModelValue> Observe(ValueTask<DataModelValue> result)
	{
		try
		{
			return await result.ConfigureAwait(false);
		}
		catch
		{
			return DataModelValue.Undefined;
		}
	}

	/// <summary>
	///     A resumed root runs with the permissions it keeps, not with those of whoever starts it again; one that keeps none
	///     is not started, and is unregistered (<see cref="Forget" />). A new root does not take the place, and the
	///     permissions, of one that is kept with its session: it is refused before anything of the session is touched.
	/// </summary>
	/// <exception cref="PersistenceException">The root keeps nothing: it ended, or never was.</exception>
	/// <exception cref="InvalidOperationException">A new root has the session of a root that is kept.</exception>
	protected override async ValueTask<StateMachineResult> Run(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		// A kept root may be started again while a machine it invoked still ends its macrostep. It is waited for before the
		// session is registered: an event that machine sends to the root is refused, and does not wait for this start.
		await WaitForPreviousStay(stateMachineClass.SessionId).ConfigureAwait(false);

		if (IsRoot(stateMachineClass) && !IsResumed(stateMachineClass) && await IsKept(stateMachineClass.SessionId).ConfigureAwait(false))
		{
			if (Logger.IsEnabled(Level.Warning))
			{
				await Logger.Write(
								Level.Warning, NewRootRefusedEventId,
								$@"New state machine is refused: a state machine with its session is kept. SessionId: [{stateMachineClass.SessionId:@sessionId}].")
							.ConfigureAwait(false);
			}

			throw new InvalidOperationException(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
		}

		if (IsRoot(stateMachineClass) && stateMachineClass is ResumedStateMachine resumedRoot)
		{
			securityContext = await Restore(resumedRoot).ConfigureAwait(false) ?? throw new PersistenceException(Resources.Exception_StateMachineIsNotKept);
		}

		return await base.Run(stateMachineClass, securityContext).ConfigureAwait(false);
	}

	private async ValueTask<bool> IsKept(SessionId sessionId)
	{
		await _removalLock.WaitAsync().ConfigureAwait(false);

		try
		{
			return await KeptRoot.IsKept(sessionId).ConfigureAwait(false);
		}
		finally
		{
			_removalLock.Release();
		}
	}

	protected override async ValueTask Forget(SessionId sessionId)
	{
		await Unregister(sessionId).ConfigureAwait(false);
		_notResumed.TryRemove(sessionId, out _);

		if (Logger.IsEnabled(Level.Warning))
		{
			await Logger.Write(
							Level.Warning, NotKeptEventId,
							$@"State machine is not resumed: no permissions are kept for it. SessionId: [{sessionId:@sessionId}].")
						.ConfigureAwait(false);
		}
	}

	protected override async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		// The machine is in its tree before it is built: what it is made of gets the suspend signal of the tree.
		await StateMachineTreeCollection.Enter(stateMachineClass.SessionId, (stateMachineClass as IInvokedStateMachine)?.ParentSessionId).ConfigureAwait(false);

		if (IsRoot(stateMachineClass) && !IsResumed(stateMachineClass) && await TryKeep(serviceProvider, stateMachineClass.SessionId).ConfigureAwait(false))
		{
			await Register(stateMachineClass.SessionId).ConfigureAwait(false);
		}

		return await base.Start(serviceProvider, stateMachineClass).ConfigureAwait(false);
	}

	/// <summary>The machines of this host stay in memory: only a host on demand suspends one that is idle.</summary>
	protected override async ValueTask WarnOfUnusedPersistence(IServiceProvider serviceProvider, SessionId sessionId)
	{
		if (await serviceProvider.GetService<ISuspendOnIdleTimeout>().ConfigureAwait(false) is { IdleTimeout: var idleTimeout } && idleTimeout != Timeout.InfiniteTimeSpan)
		{
			await Logger.Write(
							Level.Warning, IdleTimeoutUnusedEventId,
							$@"SuspendOnIdleTimeout has no effect: the host does not suspend idle state machines. SessionId: [{sessionId:@sessionId}], IdleTimeout: [{idleTimeout:@idleTimeout}].")
						.ConfigureAwait(false);
		}
	}

	/// <summary>
	///     A resumed state machine that could not be started is still suspended: it keeps its registration and its
	///     storage, and the next resume tries again. An invoked machine is resumed only by the invoke of its parent, which
	///     fails with it: nothing of it is kept. A root whose check point could not be written is kept too: the storage holds
	///     the check point before, and the next start of the host resumes it from there; an invoked machine ends with the
	///     error in its parent and is not kept. The machines a kept root invoked are suspended with it: the resumed root goes
	///     on with them, also with one whose own check point could not be written then: the root did not learn of it. A
	///     machine that is in no tree did not start, and nothing of it is touched: its tree, or the machine that invokes it,
	///     left the memory.
	/// </summary>
	protected override async ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		if (StateMachineTreeCollection.Find(stateMachineClass.SessionId) is not { } tree)
		{
			await base.Cleanup(stateMachineClass, exception, isStarted).ConfigureAwait(false);

			return;
		}

		var resumeFailed = !isStarted && IsRoot(stateMachineClass) && IsResumed(stateMachineClass);
		var isNotWritten = exception is CheckPointFailedException && (IsRoot(stateMachineClass) || tree.IsSuspendRequested);
		var hasEnded = !resumeFailed && !isNotWritten && exception is not StateMachineSuspendedException;

		if (!hasEnded)
		{
			// Before the scope is gone: it destroys the machines it invoked, unless they are being suspended.
			tree.RequestSuspend();
		}

		try
		{
			if (hasEnded && IsRoot(stateMachineClass))
			{
				await EndRestOfTree(stateMachineClass.SessionId, exception).ConfigureAwait(false);
			}

			await base.Cleanup(stateMachineClass, exception, isStarted).ConfigureAwait(false);

			if (hasEnded)
			{
				await RemoveData(stateMachineClass).ConfigureAwait(false);
			}

			if (isNotWritten)
			{
				await Logger.Write(
								Level.Warning, KeptAfterCheckPointFailureEventId,
								$@"State machine is stopped and kept: its check point is not written, the next start of the host resumes it. SessionId: [{stateMachineClass.SessionId:@sessionId}].")
							.ConfigureAwait(false);
			}
		}
		finally
		{
			await (hasEnded
				? StateMachineTreeCollection.LeaveEnded(stateMachineClass.SessionId)
				: StateMachineTreeCollection.LeaveSuspended(stateMachineClass.SessionId)).ConfigureAwait(false);
		}
	}

	/// <summary>
	///     Removes what is kept of a machine that ended. A root is unregistered before its storage is removed: if the removal
	///     fails, the next start of the host removes it (<see cref="Init" />). The storage of an invoked machine whose removal
	///     fails is removed with that of its root.
	/// </summary>
	private async ValueTask RemoveData(StateMachineClass stateMachineClass)
	{
		var step = @"unregister";

		// Only of a root it is asked whether it is kept.
		if (IsRoot(stateMachineClass))
		{
			await _removalLock.WaitAsync().ConfigureAwait(false);
		}

		try
		{
			// One that is not kept was never registered.
			if (IsRoot(stateMachineClass) && await KeptRoot.IsKept(stateMachineClass.SessionId).ConfigureAwait(false))
			{
				await Unregister(stateMachineClass.SessionId).ConfigureAwait(false);
			}

			step = @"remove storage";

			await StorageManager.RemoveStorage(stateMachineClass).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// The exception goes into the result of the machine, which often nobody awaits: the data stays.
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(
								Level.Error, CleanupFailedEventId, $@"Error on removing data of ended state machine. SessionId: [{stateMachineClass.SessionId:@sessionId}], Step: [{step:@step}].",
								ex)
							.ConfigureAwait(false);
			}

			throw;
		}
		finally
		{
			if (IsRoot(stateMachineClass))
			{
				_removalLock.Release();
			}
		}

		if (Logger.IsEnabled(Level.Debug))
		{
			await Logger.Write(Level.Debug, CleanupDoneEventId, $@"State machine ended and its storage is removed. SessionId: [{stateMachineClass.SessionId:@sessionId}].").ConfigureAwait(false);
		}
	}

	/// <summary>
	///     Reads which roots are registered. The storage of the roots unregistered since the log was compacted is removed
	///     again, as the removal after the unregister may have failed; the log keeps a root whose storage still cannot be
	///     removed as unregistered, and the next start tries again.
	/// </summary>
	private async ValueTask Init()
	{
		var sessionIds = new HashSet<SessionId>();
		var unregistered = new HashSet<SessionId>();

		foreach (var (_, type, record) in _log.Read())
		{
			var sessionId = record.GetSessionId(SessionIdKey) ?? throw new PersistenceException(Resources.Exception_IncorrectDataFormat);

			switch ((RecordType)type)
			{
				case RecordType.Registered:
					sessionIds.Add(sessionId);
					unregistered.Remove(sessionId);

					break;

				case RecordType.Unregistered:
					sessionIds.Remove(sessionId);
					unregistered.Add(sessionId);

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		var removed = unregistered.Count;

		foreach (var sessionId in unregistered.ToArray())
		{
			try
			{
				await StorageManager.RemoveTree(sessionId).ConfigureAwait(false);

				unregistered.Remove(sessionId);
			}
			catch (Exception ex)
			{
				removed--;

				await Logger.Write(Level.Error, CleanupFailedEventId, $@"Error on removing data of ended state machine. SessionId: [{sessionId:@sessionId}], Step: [remove storage].", ex)
							.ConfigureAwait(false);
			}
		}

		if (removed > 0)
		{
			await Logger.Write(Level.Debug, UnregisteredRemovedEventId, $@"Storage of state machines unregistered before the host started is removed. Count: [{removed:@count}].")
						.ConfigureAwait(false);
		}

		await _log.Compact(
					  sessionIds.Count + unregistered.Count, () =>
															 {
																 foreach (var sessionId in sessionIds)
																 {
																	 _log.Append((int)RecordType.Registered).AddId(SessionIdKey, sessionId);
																 }

																 foreach (var sessionId in unregistered)
																 {
																	 _log.Append((int)RecordType.Unregistered).AddId(SessionIdKey, sessionId);
																 }
															 })
				  .ConfigureAwait(false);

		foreach (var sessionId in sessionIds)
		{
			_notResumed.TryAdd(sessionId, value: true);
		}
	}

	private ValueTask Register(SessionId sessionId) => Write(RecordType.Registered, sessionId);

	private ValueTask Unregister(SessionId sessionId) => Write(RecordType.Unregistered, sessionId);

	private async ValueTask Write(RecordType type, SessionId sessionId)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			_log.Append((int)type).AddId(SessionIdKey, sessionId);

			await _log.Commit().ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	private enum RecordType
	{
		Registered = 1,

		Unregistered = 2
	}
}
