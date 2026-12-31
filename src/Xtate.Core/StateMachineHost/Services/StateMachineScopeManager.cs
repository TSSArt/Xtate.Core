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
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class StateMachineScopeManager : IStateMachineScopeManager, IDisposable, IAsyncDisposable
{
	private const int StartingEventId = 14901;

	private const int EndedEventId = 14902;

	private const int CleanupFailedEventId = 14903;

	private const int CleanupAfterFailedStartEventId = 14904;

	private const int TerminatedEventId = 14905;

	private const int DestroyAllEventId = 14906;

	private const int HostDisposedEventId = 14907;

	private const int PersistenceUnusedEventId = 14908;

	private const int XIncludeAllowedEventId = 14909;

	private const int IgnoreUnhandledErrorsEventId = 14910;

	private const int RestOfTreeDestroyedEventId = 14911;

	/// <summary>
	///     The results of the state machines that are being cleaned up: they may have left <see cref="_scopes" /> already,
	///     while their storage is still being removed. In it before they leave there.
	/// </summary>
	private readonly ConcurrentDictionary<Task, StateMachineClass> _inCleanup = new();

	private ConcurrentDictionary<SessionId, (StateMachineClass Class, IServiceScope Scope, Task<IStateMachineController?> Controller, Task<DataModelValue> Result)>? _scopes = new();

	public required ILogger<StateMachineScopeManager> LoggerBase { private get; [SetByIoC] init; }

	public required IServiceScopeFactory ServiceScopeFactory { private get; [SetByIoC] init; }

	public required StateMachineCollection StateMachineCollection { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { protected get; [SetByIoC] init; }

	/// <summary>The option of the host; a state machine may have its own.</summary>
	public required IXIncludeOptions? HostXIncludeOptions { private get; [SetByIoC] init; }

	/// <summary>The option of the host; a state machine may have its own.</summary>
	public required IUnhandledErrorBehaviour? HostUnhandledErrorBehaviour { private get; [SetByIoC] init; }

	/// <summary>
	///     The host that is disposed tells it here: the container disposes this manager only after the scope of the last state
	///     machine, and a state machine that runs does not give its scope up by itself.
	/// </summary>
	public required DisposeToken DisposeToken
	{
		[SetByIoC] init => value.Token.Register(HostDisposed);
	}

	/// <summary>The number of state machines that are in memory or are being started.</summary>
	protected int CountInMemory => _scopes?.Count ?? 0;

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

			await LoggerBase.Write(Level.Warning, TerminatedEventId, $@"State machine is terminated without its exit handlers. SessionId: [{sessionId:@sessionId}]").ConfigureAwait(false);

			try
			{
				await entry.Result.ConfigureAwait(false);
			}
			catch (OperationCanceledException) { }
		}
	}

	public virtual async ValueTask DestroyAll(Exception? reason = null)
	{
		if (_scopes is { Count: > 0 } scopes)
		{
			await LoggerBase.Write(Level.Info, DestroyAllEventId, $@"Destroy all state machines. Count: [{scopes.Count:@count}]").ConfigureAwait(false);
		}

		var destroyed = Task.WhenAll(DestroyTasks(reason));

		// Read after the scopes, as for a wait. How such a state machine ended is not a failure of this destroy.
		var cleanedUp = _inCleanup.Keys.Select(static result => Task.WhenAny(result));

		await Task.WhenAll([destroyed, .. cleanedUp]).ConfigureAwait(false);
	}

	public virtual ValueTask WaitAll() => new(Task.WhenAll(WaitTasks()));

#endregion

	private void HostDisposed()
	{
		if (_scopes is { IsEmpty: false } scopes)
		{
			LoggerBase.Write(Level.Warning, HostDisposedEventId, $@"The host is disposed without a stop while state machines are in memory. Count: [{scopes.Count:@count}]").Forget(TaskMonitor);
		}

		// Also without a state machine in memory: one may be about to start.
		EndAll();
	}

	/// <summary>Ends the state machines of a host that is disposed without a stop: without their exit handlers.</summary>
	protected virtual void EndAll() => DisposeAsyncCore().Forget(TaskMonitor);

	/// <summary>Whether a state machine of the session is in memory, or is being started.</summary>
	protected bool IsInMemory(SessionId sessionId) => _scopes?.ContainsKey(sessionId) == true;

	protected virtual async ValueTask<StateMachineResult> Run(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		Infra.Requires(stateMachineClass);
		Infra.Requires(securityContext);

		var controllerTcs = new TaskCompletionSource<IStateMachineController?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var resultTcs = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var serviceProvider = CreateServiceScope(stateMachineClass, securityContext, controllerTcs.Task, resultTcs.Task).ServiceProvider;

		IStateMachineController controller;
		var stopwatch = Stopwatch.StartNew();

		try
		{
			// The session is known before anything of the start waits: an event for it waits for the state machine.
			StateMachineCollection.Register(stateMachineClass.SessionId);

			await LogStarting(stateMachineClass, securityContext).ConfigureAwait(false);

			controller = await Start(serviceProvider, stateMachineClass).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			controllerTcs.SetResult(null);

			try
			{
				await CleanupInWait(stateMachineClass, ex, isStarted: false, resultTcs.Task).ConfigureAwait(false);
			}
			catch (Exception cleanupException)
			{
				// The starter gets the failure of the start, which is the cause; the failure of the cleanup is recorded here.
				await LoggerBase.Write(
									Level.Error, CleanupAfterFailedStartEventId,
									$@"Cleanup after the failed start of the state machine failed. SessionId: [{stateMachineClass.SessionId:@sessionId}], StartFailure: [{ex.GetType().Name:@startFailure}]",
									cleanupException)
								.ConfigureAwait(false);
			}
			finally
			{
				// The failure of the start goes to the starter; whoever waits for the end of the state machine only learns that it ended.
				resultTcs.SetResult(DataModelValue.Undefined);
			}

			throw;
		}

		controllerTcs.SetResult(controller);

		WaitAndCleanup(stateMachineClass, controller, resultTcs, stopwatch).Forget(TaskMonitor);

		return new StateMachineResult(resultTcs.Task);
	}

	/// <summary>
	///     Records which state machine starts, from where and with which permissions. Not its arguments, host data or
	///     invoke data.
	/// </summary>
	private ValueTask LogStarting(StateMachineClass stateMachineClass, SecurityContext securityContext)
	{
		var location = ((IStateMachineLocation)stateMachineClass).Location;
		var parentSessionId = (stateMachineClass as IParentStateMachineSessionId)?.ParentSessionId;

		return LoggerBase.Write(
			Level.Info,
			StartingEventId,
			$@"State machine is starting. SessionId: [{stateMachineClass.SessionId:@sessionId}], ParentSessionId: [{parentSessionId:@parentSessionId}], Location: [{location?.ToLogString():@location}], Resumed: [{stateMachineClass is ResumedStateMachine:@resumed}], Permissions: [{securityContext.Permissions:@permissions}]");
	}

	/// <summary>How the state machine ended, in a word for the log.</summary>
	protected virtual string GetOutcome(Exception? exception) =>
		exception switch
		{
			null                                                 => @"completed",
			StateMachineDestroyedException { IsRequested: true } => @"destroyed",
			OperationCanceledException                           => @"cancelled",
			_                                                    => @"failed"
		};

	private async ValueTask WaitAndCleanup(StateMachineClass stateMachineClass,
										   IStateMachineController controller,
										   TaskCompletionSource<DataModelValue> resultTcs,
										   Stopwatch stopwatch)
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

		// The exception of a failure is logged by the task monitor of the controller; here is only how the state machine ended.
		await LoggerBase.Write(
							Level.Info, EndedEventId,
							$@"State machine ended. SessionId: [{stateMachineClass.SessionId:@sessionId}], Outcome: [{GetOutcome(exception):@outcome}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
						.ConfigureAwait(false);

		try
		{
			await CleanupInWait(stateMachineClass, exception, isStarted: true, resultTcs.Task).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			cleanupException = ex;

			// The result is read by nobody for a state machine started by the host or by <start>.
			await LoggerBase.Write(
								ex is OperationCanceledException ? Level.Debug : Level.Error, CleanupFailedEventId,
								$@"Cleanup of the state machine failed. SessionId: [{stateMachineClass.SessionId:@sessionId}]", ex)
							.ConfigureAwait(false);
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

	/// <summary>
	///     Who waits for the state machines, or destroys them all, waits for the cleanup too (<see cref="WaitAll" />,
	///     <see cref="DestroyAll" />).
	/// </summary>
	private async ValueTask CleanupInWait(StateMachineClass stateMachineClass,
										  Exception? exception,
										  bool isStarted,
										  Task result)
	{
		_inCleanup.TryAdd(result, stateMachineClass);

		try
		{
			await Cleanup(stateMachineClass, exception, isStarted).ConfigureAwait(false);
		}
		finally
		{
			_inCleanup.TryRemove(result, out _);
		}
	}

	/// <summary>
	///     Destroys what is left in memory of the tree of a root that ended, and waits for its cleanup too: only then nobody
	///     writes any more into the storage of the tree. Called while the root still has its session: a new root with the
	///     same one, whose tree has the same storage, is not let in meanwhile. How the others ended is not a failure of
	///     the root.
	/// </summary>
	/// <param name="rootSessionId">The session of the root.</param>
	/// <param name="reason">What the root ended with, which ends its tree too; <see langword="null" /> when it completed.</param>
	protected async ValueTask EndRestOfTree(SessionId rootSessionId, Exception? reason)
	{
		// Again until nothing is left: one that goes on to the end of its macrostep may invoke another one meanwhile.
		while (await EndInvokedInMemory(rootSessionId, reason).ConfigureAwait(false)) { }
	}

	/// <summary>Whether there was a state machine to wait for.</summary>
	private async ValueTask<bool> EndInvokedInMemory(SessionId rootSessionId, Exception? reason)
	{
		var running = _scopes is { } scopes ? scopes.Values.Where(entry => !entry.Result.IsCompleted && IsInvokedIn(entry.Class)).ToList() : [];

		// Read after the scopes: a state machine is here before it leaves there.
		var inCleanup = _inCleanup.Where(entry => !entry.Key.IsCompleted && IsInvokedIn(entry.Value)).Select(static entry => entry.Key).ToList();

		// One in its cleanup has ended by itself.
		running.RemoveAll(entry => inCleanup.Contains(entry.Result));

		if (running.Count > 0)
		{
			await LoggerBase.Write(
								Level.Info, RestOfTreeDestroyedEventId,
								$@"The root state machine ended: the state machines left of its tree are destroyed. RootSessionId: [{rootSessionId:@rootSessionId}], Count: [{running.Count:@count}]")
							.ConfigureAwait(false);
		}

		await Task.WhenAll([.. running.Select(entry => End(entry.Controller, entry.Result)), .. inCleanup.Select(static result => Task.WhenAny(result))]).ConfigureAwait(false);

		return running.Count > 0 || inCleanup.Count > 0;

		bool IsInvokedIn(StateMachineClass stateMachineClass) => stateMachineClass is IInvokedStateMachine invoked && invoked.RootSessionId == rootSessionId;

		async Task End(Task<IStateMachineController?> controllerTask, Task result)
		{
			if (await controllerTask.ConfigureAwait(false) is { } controller)
			{
				await Task.WhenAny(controller.Destroy(reason).AsTask()).ConfigureAwait(false);
			}

			await Task.WhenAny(result).ConfigureAwait(false);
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

	private HashSet<Task> WaitTasks()
	{
		HashSet<Task> results = [];

		if (_scopes is not { } scopes)
		{
			return results;
		}

		foreach (var entry in scopes)
		{
			results.Add(entry.Value.Result);
		}

		// Read after the scopes: a state machine is here before it leaves there.
		foreach (var entry in _inCleanup)
		{
			results.Add(entry.Key);
		}

		return results;
	}

	protected virtual async ValueTask<IStateMachineController> Start(IServiceProvider serviceProvider, StateMachineClass stateMachineClass)
	{
		await WarnOfUnusedPersistence(serviceProvider, stateMachineClass.SessionId).ConfigureAwait(false);
		await WarnOfRelaxedOptions(serviceProvider, stateMachineClass.SessionId).ConfigureAwait(false);

		var stateMachineController = await serviceProvider.GetRequiredService<IStateMachineController>().ConfigureAwait(false);

		StateMachineCollection.SetController(stateMachineClass.SessionId, stateMachineController);

		return stateMachineController;
	}

	/// <summary>
	///     Records that the options of the state machine ask for a persistence this host does not give: the state machine
	///     runs without it. This host gives none.
	/// </summary>
	protected virtual async ValueTask WarnOfUnusedPersistence(IServiceProvider serviceProvider, SessionId sessionId)
	{
		if (await serviceProvider.GetService<IPersistenceOptions>().ConfigureAwait(false) is { PersistenceLevel: not PersistenceLevel.None } options)
		{
			await LoggerBase.Write(
								Level.Warning, PersistenceUnusedEventId,
								$@"PersistenceLevel has no effect: persistence is off for the host. SessionId: [{sessionId:@sessionId}], PersistenceLevel: [{options.PersistenceLevel:@persistenceLevel}].")
							.ConfigureAwait(false);
		}
	}

	/// <summary>Records what the state machine allows itself and the host does not allow to all.</summary>
	private async ValueTask WarnOfRelaxedOptions(IServiceProvider serviceProvider, SessionId sessionId)
	{
		if (HostXIncludeOptions is not { XIncludeAllowed: true } && await serviceProvider.GetService<IXIncludeOptions>().ConfigureAwait(false) is { XIncludeAllowed: true } xIncludeOptions)
		{
			await LoggerBase.Write(
								Level.Warning, XIncludeAllowedEventId,
								$@"XInclude is allowed for the state machine: its document may include other documents. SessionId: [{sessionId:@sessionId}], MaxNestingLevel: [{xIncludeOptions.MaxNestingLevel:@maxNestingLevel}].")
							.ConfigureAwait(false);
		}

		if (HostUnhandledErrorBehaviour is not { Behaviour: UnhandledErrorBehaviour.IgnoreError }
			&& await serviceProvider.GetService<IUnhandledErrorBehaviour>().ConfigureAwait(false) is { Behaviour: UnhandledErrorBehaviour.IgnoreError })
		{
			await LoggerBase.Write(
								Level.Warning, IgnoreUnhandledErrorsEventId,
								$@"Unhandled errors are ignored for the state machine: it goes on after an error that no transition handles. SessionId: [{sessionId:@sessionId}].")
							.ConfigureAwait(false);
		}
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

		if (scopes.TryAdd(stateMachineClass.SessionId, (stateMachineClass, serviceScope, controllerTask, resultTask)))
		{
			// Disposed meanwhile: nobody looks into these scopes any more, so nobody would end the state machine.
			if (_scopes is null && scopes.TryRemove(stateMachineClass.SessionId, out _))
			{
				serviceScope.Dispose();

				Infra.EnsureNotDisposed(condition: false, this);
			}

			return serviceScope;
		}

		serviceScope.Dispose();

		throw Infra.Fail<Exception>(Resources.Exception_MoreThanOneStateMachineWithSameSessionId);
	}

	/// <summary>Frees the session and the scope of a state machine that is not in memory any more.</summary>
	/// <param name="stateMachineClass">The state machine.</param>
	/// <param name="exception">What it ended with, or what its start failed with; <see langword="null" /> when it completed.</param>
	/// <param name="isStarted">Whether the state machine was started; when not, its start failed, and it did not run.</param>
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
