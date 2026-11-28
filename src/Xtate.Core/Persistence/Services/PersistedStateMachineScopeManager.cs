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
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedStateMachineScopeManager : StateMachineScopeManager, IAsyncInitialization, IPersistedStateMachineScopeManager
{
	private const int Operation = 0;

	private const int Add = 1;

	private const int Remove = 2;

	private const int SessionIdKey = 3;

	/// <summary>
	///     The permissions (<see cref="SecurityPermissions" />) the state machine was started with: it is resumed with
	///     the same.
	/// </summary>
	private const int PermissionsKey = 4;

	private readonly AsyncInit<PersistedStateMachineScopeManager> _asyncInit = new(m => m.Init());

	private readonly Bucket _bucket;

	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	private int _record;

	public required ITransactionalStorage Storage
	{
		private get;
		[SetByIoC]
		init
		{
			_bucket = new Bucket(value);
			field = value;
		}
	}

	public required ITaskMonitor PersistedTaskMonitor { private get; [SetByIoC] init; }

	public required SuspendEventDispatcher SuspendEventDispatcher { private get; [SetByIoC] init; }

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_asyncInit);

#endregion

#region Interface IPersistedStateMachineScopeManager

	public async ValueTask SuspendAll()
	{
		SuspendEventDispatcher.Suspend(true);

		var waitAll = WaitAll().AsTask();

		try
		{
			await waitAll.ConfigureAwait(false);
		}
		catch when (waitAll.Exception is { } ex)
		{
			ex.Handle(e => e is StateMachineSuspendedException);
		}
	}

#endregion

	private async Task Resume(ResumedStateMachine stateMachine, SecurityContext securityContext)
	{
		var stateMachineResult = await Run(stateMachine, securityContext).ConfigureAwait(false);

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

	private bool IsAutoResumeOnInit(StateMachineClass stateMachineClass) => stateMachineClass is not IInvokedStateMachine;

	protected override async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		if (IsAutoResumeOnInit(stateMachineClass) && stateMachineClass is not ResumedStateMachine)
		{
			var securityContext = await serviceProvider.GetRequiredService<SecurityContext>().ConfigureAwait(false);

			await Register(stateMachineClass.SessionId, securityContext.Permissions).ConfigureAwait(false);
		}

		return await base.Start(serviceProvider, stateMachineClass).ConfigureAwait(false);
	}

	protected override async ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception)
	{
		await base.Cleanup(stateMachineClass, exception).ConfigureAwait(false);

		if (exception is not StateMachineSuspendedException)
		{
			if (IsAutoResumeOnInit(stateMachineClass))
			{
				await Unregister(stateMachineClass.SessionId).ConfigureAwait(false);
			}

			await StorageManager.RemoveStorage(stateMachineClass.SessionId).ConfigureAwait(false);
		}
	}

	private async ValueTask Init()
	{
		var entries = new Dictionary<SessionId, SecurityPermissions>();

		var shrink = false;

		while (true)
		{
			var recordBucket = _bucket.Nested(_record);

			if (!recordBucket.TryGet(Operation, out int operation))
			{
				break;
			}

			var sessionId = _bucket.Nested(_record).GetSessionId(SessionIdKey);

			Infra.NotNull(sessionId);

			if (operation is Add)
			{
				// A record without permissions is not expected; its state machine gets none rather than more than it had.
				entries.Add(sessionId, recordBucket.TryGet(PermissionsKey, out int permissions) ? (SecurityPermissions)permissions : SecurityPermissions.None);
			}

			if (operation is Remove)
			{
				shrink = true;

				entries.Remove(sessionId);
			}

			_record++;
		}

		if (shrink)
		{
			_bucket.RemoveSubtree(Bucket.RootKey);

			_record = 0;

			foreach (var entry in entries)
			{
				AddRecord(entry.Key, entry.Value);
			}

			await Storage.CheckPoint(0).ConfigureAwait(false);

			await Storage.Shrink().ConfigureAwait(false);
		}

		if (entries.Count > 0)
		{
			var index = 0;
			var resumeTasks = new Task[entries.Count];

			foreach (var entry in entries)
			{
				resumeTasks[index++] = Resume(new ResumedStateMachine(entry.Key), SecurityContext.Create(entry.Value));
			}

			await Task.WhenAll(resumeTasks).ConfigureAwait(false);
		}
	}

	private void AddRecord(SessionId sessionId, SecurityPermissions permissions)
	{
		var bucket = _bucket.Nested(_record++);
		bucket.Add(Operation, Add);
		bucket.AddId(SessionIdKey, sessionId);
		bucket.Add(PermissionsKey, (int)permissions);
	}

	private async ValueTask Register(SessionId sessionId, SecurityPermissions permissions)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			AddRecord(sessionId, permissions);

			await Storage.CheckPoint(0).ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	private async ValueTask Unregister(SessionId sessionId)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var bucket = _bucket.Nested(_record++);
			bucket.Add(Operation, Remove);
			bucket.AddId(SessionIdKey, sessionId);

			await Storage.CheckPoint(0).ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}
}
