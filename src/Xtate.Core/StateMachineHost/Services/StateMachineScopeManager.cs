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
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class StateMachineScopeManager : IStateMachineScopeManager, IDisposable, IAsyncDisposable
{
	private ConcurrentDictionary<SessionId, (IServiceScope Scope, Task<IStateMachineController?> Controller, Task<DataModelValue> Result)>? _scopes = new();

	public required IServiceScopeFactory ServiceScopeFactory { private get; [SetByIoC] init; }

	public required IStateMachineCollection StateMachineCollection { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IStateMachineScopeManager

	public async ValueTask<DataModelValue> Execute(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		var stateMachineResult = await Run(stateMachineClass, securityContext).ConfigureAwait(false);

		return await stateMachineResult.GetResult().ConfigureAwait(false);
	}

	public ValueTask<StateMachineResult> Start(StateMachineClass stateMachineClass, SecurityContext securityContext) => Run(stateMachineClass, securityContext);

	public virtual async ValueTask Destroy(SessionId sessionId, Exception? reason = null)
	{
		if (_scopes?.TryGetValue(sessionId, out var entry) == true)
		{
			if (await entry.Controller.ConfigureAwait(false) is { } controller)
			{
				await controller.Destroy(reason).ConfigureAwait(false);
			}

			try
			{
				await entry.Result.ConfigureAwait(false);
			}
			catch (StateMachineDestroyedException) { }
		}
	}

	public virtual async ValueTask Terminate(SessionId sessionId)
	{
		if (_scopes?.TryRemove(sessionId, out var entry) == true)
		{
			await entry.Scope.DisposeAsync().ConfigureAwait(false);

			try
			{
				await entry.Result.ConfigureAwait(false);
			}
			catch (OperationCanceledException) { }
		}
	}

	public virtual ValueTask DestroyAll(Exception? reason = null) => new(Task.WhenAll(DestroyTasks(reason)));

	public virtual ValueTask WaitAll() => new(Task.WhenAll(WaitTasks()));

#endregion

	/// <summary>Whether a state machine of the session is in memory, or is being started.</summary>
	protected bool IsInMemory(SessionId sessionId) => _scopes?.ContainsKey(sessionId) == true;

	/// <summary>The number of state machines that are in memory or are being started.</summary>
	protected int CountInMemory => _scopes?.Count ?? 0;

	protected virtual async ValueTask<StateMachineResult> Run(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		Infra.Requires(stateMachineClass);
		Infra.Requires(securityContext);

		var controllerTcs = new TaskCompletionSource<IStateMachineController?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var resultTcs = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var serviceProvider = CreateServiceScope(stateMachineClass, securityContext, controllerTcs.Task, resultTcs.Task).ServiceProvider;

		IStateMachineController controller;

		try
		{
			// The session is known before anything of the start waits: an event for it waits for the state machine.
			StateMachineCollection.Register(stateMachineClass.SessionId);

			controller = await Start(serviceProvider, stateMachineClass).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			controllerTcs.SetResult(null);

			try
			{
				await Cleanup(stateMachineClass, ex, isStarted: false).ConfigureAwait(false);
			}
			finally
			{
				// The failure of the start goes to the starter; whoever waits for the end of the state machine only learns that it ended.
				resultTcs.SetResult(DataModelValue.Undefined);
			}

			throw;
		}

		controllerTcs.SetResult(controller);

		WaitAndCleanup(stateMachineClass, controller, resultTcs).Forget(TaskMonitor);

		return new StateMachineResult(resultTcs.Task);
	}

	private async ValueTask WaitAndCleanup(StateMachineClass stateMachineClass, IStateMachineController controller, TaskCompletionSource<DataModelValue> resultTcs)
	{
		Exception? exception = null;
		Exception? cleanupException = null;
		var resultValue = DataModelValue.Undefined;

		try
		{
			resultValue = await controller.GetResult().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			exception = ex;
		}

		try
		{
			await Cleanup(stateMachineClass, exception, isStarted: true).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			cleanupException = ex;
		}

		switch (exception, cleanupException)
		{
			case (null, null): resultTcs.SetResult(resultValue); break;

			case (OperationCanceledException ocx, null or OperationCanceledException): resultTcs.SetCanceled(ocx.CancellationToken); break;

			case (null, OperationCanceledException ocx): resultTcs.SetCanceled(ocx.CancellationToken); break;

			case (not null, null): resultTcs.SetException(exception); break;

			case (null, not null): resultTcs.SetException(cleanupException); break;

			case (not null, not null): resultTcs.SetException([exception, cleanupException]); break;
		}
	}

	private IEnumerable<Task> DestroyTasks(Exception? reason)
	{
		if (_scopes is not { } scopes)
		{
			yield break;
		}

		foreach (var entry in scopes)
		{
			yield return Destroy(entry.Key, reason).AsTask();
		}
	}

	private IEnumerable<Task> WaitTasks()
	{
		if (_scopes is not { } scopes)
		{
			yield break;
		}

		foreach (var entry in scopes)
		{
			yield return entry.Value.Result;
		}
	}

	protected virtual async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		var stateMachineController = await serviceProvider.GetRequiredService<IStateMachineController>().ConfigureAwait(false);

		StateMachineCollection.SetController(stateMachineClass.SessionId, stateMachineController);

		return stateMachineController;
	}

	private IServiceScope CreateServiceScope(StateMachineClass stateMachineClass,
											 SecurityContext securityContext,
											 Task<IStateMachineController?> controllerTask,
											 Task<DataModelValue> resultTask)
	{
		var scopes = _scopes;
		Infra.EnsureNotDisposed(scopes is not null, this);

		// The scope of the state machine holds its security context; the scope of anything it invokes is made from this one and gets the same.
		var serviceScope = ServiceScopeFactory.CreateScope(services =>
														   {
															   stateMachineClass.AddServices(services);
															   services.AddConstant(securityContext);
														   });

		if (scopes.TryAdd(stateMachineClass.SessionId, (serviceScope, controllerTask, resultTask)))
		{
			return serviceScope;
		}

		serviceScope.Dispose();

		throw Infra.Fail<Exception>(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
	}

	/// <summary>Frees the session and the scope of a state machine that is not in memory any more.</summary>
	/// <param name="stateMachineClass">The state machine.</param>
	/// <param name="exception">What it ended with, or what its start failed with; <see langword="null" /> when it completed.</param>
	/// <param name="isStarted">Whether the state machine was started; when not, its start failed and it did not run.</param>
	protected virtual async ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
	{
		StateMachineCollection.Unregister(stateMachineClass.SessionId);

		if (_scopes?.TryRemove(stateMachineClass.SessionId, out var entry) == true)
		{
			await entry.Scope.DisposeAsync().ConfigureAwait(false);
		}
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing && _scopes is { } scopes)
		{
			_scopes = null;

			while (scopes.TryTake(out _, out var entry))
			{
				entry.Scope.Dispose();
			}
		}
	}

	protected virtual async ValueTask DisposeAsyncCore()
	{
		if (_scopes is { } scopes)
		{
			_scopes = null;

			while (scopes.TryTake(out _, out var entry))
			{
				await entry.Scope.DisposeAsync().ConfigureAwait(false);
			}
		}
	}
}
