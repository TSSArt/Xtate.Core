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
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

/// <summary>
///     Keeps every root state machine the host started until it ended, and resumes them all when the host starts. A root
///     keeps the permissions it was started with (<see cref="KeptPermissions" />) and is resumed with the same.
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

	private readonly AsyncInit<PersistedStateMachineScopeManager> _asyncInit = new(m => m.Init());

	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>
	///     The roots registered when the log was read that did not run yet. A root whose resume failed stays here: the next
	///     start of the host tries it again.
	/// </summary>
	private readonly ConcurrentDictionary<SessionId, bool> _notResumed = new();

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	public required KeptPermissions KeptPermissions { private get; [SetByIoC] init; }

	public required ILogger<PersistedStateMachineScopeManager> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	/// <summary>
	///     Reads the log, which must be read before anything is appended to it, and resumes nothing: a resumed state machine
	///     asks for this scope manager, which would still be being created.
	/// </summary>
	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_asyncInit);

#endregion

#region Interface IPersistedStateMachineScopeManager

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

#endregion

	/// <returns>Whether the state machine was resumed.</returns>
	private async Task<bool> Resume(SessionId sessionId)
	{
		try
		{
			// It runs with the permissions it keeps. One that keeps none ended after its storage was removed, before it was
			// unregistered: it is not resumed.
			if (await KeptPermissions.Restore(sessionId).ConfigureAwait(false) is not { } securityContext)
			{
				await Unregister(sessionId).ConfigureAwait(false);
				_notResumed.TryRemove(sessionId, out _);

				if (Logger.IsEnabled(Level.Warning))
				{
					await Logger.Write(
									Level.Warning, NotKeptEventId,
									$@"Registered state machine is not resumed and is unregistered: no permissions are kept for it. SessionId: [{sessionId:@sessionId}].")
								.ConfigureAwait(false);
				}

				return false;
			}

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, ResumingEventId, $@"Resuming state machine. SessionId: [{sessionId:@sessionId}], Permissions: [{securityContext.Permissions:@permissions}].")
							.ConfigureAwait(false);
			}

			// The permissions are read above: base.Run takes them as they are.
			var stateMachineResult = await base.Run(new ResumedStateMachine(sessionId), securityContext).ConfigureAwait(false);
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
	///     is not started, and is unregistered as in <see cref="Resume" />.
	/// </summary>
	/// <exception cref="PersistenceException">The root keeps nothing: it ended, or never was.</exception>
	protected override async ValueTask<StateMachineResult> Run(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		if (IsRoot(stateMachineClass) && IsResumed(stateMachineClass))
		{
			if (await KeptPermissions.Restore(stateMachineClass.SessionId).ConfigureAwait(false) is not { } keptSecurityContext)
			{
				await Unregister(stateMachineClass.SessionId).ConfigureAwait(false);

				throw new PersistenceException(Resources.Exception_StateMachineIsNotKept);
			}

			securityContext = keptSecurityContext;
		}

		return await base.Run(stateMachineClass, securityContext).ConfigureAwait(false);
	}

	protected override async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		if (IsRoot(stateMachineClass) && !IsResumed(stateMachineClass))
		{
			var securityContext = await serviceProvider.GetRequiredService<SecurityContext>().ConfigureAwait(false);

			await KeptPermissions.Keep(stateMachineClass.SessionId, securityContext).ConfigureAwait(false);

			await Register(stateMachineClass.SessionId).ConfigureAwait(false);
		}

		return await base.Start(serviceProvider, stateMachineClass).ConfigureAwait(false);
	}

	/// <summary>
	///     A resumed state machine that could not be started is still suspended: it keeps its registration and its
	///     storage, and the next resume tries again. An invoked machine is resumed only by the invoke of its parent, which
	///     fails with it: nothing of it is kept.
	/// </summary>
	protected override async ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		await base.Cleanup(stateMachineClass, exception, isStarted).ConfigureAwait(false);

		var resumeFailed = !isStarted && IsRoot(stateMachineClass) && IsResumed(stateMachineClass);

		if (!resumeFailed && exception is not StateMachineSuspendedException)
		{
			var step = @"unregister";

			try
			{
				if (IsRoot(stateMachineClass))
				{
					await Unregister(stateMachineClass.SessionId).ConfigureAwait(false);
				}

				step = @"remove storage";

				await StorageManager.RemoveStorage(stateMachineClass.SessionId).ConfigureAwait(false);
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

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, CleanupDoneEventId, $@"State machine ended and its storage is removed. SessionId: [{stateMachineClass.SessionId:@sessionId}].").ConfigureAwait(false);
			}
		}
	}

	private async ValueTask Init()
	{
		var sessionIds = new HashSet<SessionId>();

		foreach (var (_, type, record) in _log.Read())
		{
			var sessionId = record.GetSessionId(SessionIdKey) ?? throw new PersistenceException(Resources.Exception_IncorrectDataFormat);

			switch ((RecordType)type)
			{
				case RecordType.Registered:
					sessionIds.Add(sessionId);

					break;

				case RecordType.Unregistered:
					sessionIds.Remove(sessionId);

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		await _log.Compact(
					  sessionIds.Count, () =>
										{
											foreach (var sessionId in sessionIds)
											{
												_log.Append((int)RecordType.Registered).AddId(SessionIdKey, sessionId);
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
