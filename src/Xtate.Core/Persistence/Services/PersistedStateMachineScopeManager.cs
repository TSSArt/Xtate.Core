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

	private readonly AsyncInit<PersistedStateMachineScopeManager> _asyncInit = new(m => m.Init());

	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	public required ITaskMonitor PersistedTaskMonitor { private get; [SetByIoC] init; }

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	public required KeptPermissions KeptPermissions { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_asyncInit);

#endregion

	private async Task Resume(SessionId sessionId)
	{
		// It runs with the permissions it keeps. One that keeps none ended after its storage was removed, before it was
		// unregistered: it is not resumed.
		if (await KeptPermissions.Restore(sessionId).ConfigureAwait(false) is not { } securityContext)
		{
			await Unregister(sessionId).ConfigureAwait(false);

			return;
		}

		// The permissions are read above: base.Run takes them as they are.
		var stateMachineResult = await base.Run(new ResumedStateMachine(sessionId), securityContext).ConfigureAwait(false);

		IgnoreSuspension(stateMachineResult.GetResult()).Forget(PersistedTaskMonitor);
	}

	/// <summary>
	///     Nobody waits for the result of a resumed state machine, so the task monitor observes it. Suspending the machine
	///     again (when the host is suspended) is the expected way for it to end and is not reported as a failure.
	/// </summary>
	private static async ValueTask<DataModelValue> IgnoreSuspension(ValueTask<DataModelValue> result)
	{
		try
		{
			return await result.ConfigureAwait(false);
		}
		catch (StateMachineSuspendedException)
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
			if (IsRoot(stateMachineClass))
			{
				await Unregister(stateMachineClass.SessionId).ConfigureAwait(false);
			}

			await StorageManager.RemoveStorage(stateMachineClass.SessionId).ConfigureAwait(false);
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

		await _log.Compact(sessionIds.Count, () =>
											 {
												 foreach (var sessionId in sessionIds)
												 {
													 _log.Append((int)RecordType.Registered).AddId(SessionIdKey, sessionId);
												 }
											 }).ConfigureAwait(false);

		await Task.WhenAll(sessionIds.Select(Resume)).ConfigureAwait(false);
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
