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
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class ExternalServiceScopeManager : IExternalServiceScopeManager, IDisposable, IAsyncDisposable
{
	private const int CleanupFailedEventId = 14501;

	private const int CleanupAfterFailedStartEventId = 14502;

	private const int EndedEventId = 14503;

	/// <summary>
	///     The scope of each running invoke. Whoever removes a scope from here, the cancel, the end of that invoke or the
	///     disposal, also unregisters the invoke: an invoke started again with the same id keeps its own registration.
	/// </summary>
	private ExtDictionary<InvokeId, IServiceScope>? _scopes = [];

	public required ILogger<ExternalServiceScopeManager> LoggerBase { private get; [SetByIoC] init; }

	public required IServiceScopeFactory ServiceScopeFactory { private get; [SetByIoC] init; }

	public required IExternalServiceCollection ExternalServiceCollection { private get; [SetByIoC] init; }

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

#region Interface IExternalServiceScopeManager

	public virtual ValueTask<ExternalServiceResult> Start(ExternalServiceClass externalServiceClass, CancellationToken token) => Start(externalServiceClass, new ExternalServiceState(), token);

	public virtual async ValueTask Cancel(InvokeId invokeId, Exception? reason, CancellationToken token)
	{
		if (_scopes is not { } scopes || !scopes.TryRemove(invokeId, out var serviceScope))
		{
			return;
		}

		ExternalServiceCollection.Unregister(invokeId);

		try
		{
			var externalService = await serviceScope.ServiceProvider.GetRequiredService<IExternalService>().ConfigureAwait(false);

			await externalService.Destroy(reason).ConfigureAwait(false);
		}
		finally
		{
			await serviceScope.DisposeAsync().ConfigureAwait(false);
		}
	}

#endregion

	/// <summary>Starts the service of the invoke with its state: a new one, or the one a persisted invoke kept.</summary>
	protected async ValueTask<ExternalServiceResult> Start(ExternalServiceClass externalServiceClass, IExternalServiceState state, CancellationToken token)
	{
		var serviceScope = CreateServiceScope(externalServiceClass, state);

		IExternalServiceController controller;

		try
		{
			controller = await Start(serviceScope.ServiceProvider, externalServiceClass.InvokeId).WaitAsync(TaskMonitor, token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			try
			{
				await Cleanup(externalServiceClass.InvokeId, serviceScope).ConfigureAwait(false);
			}
			catch (Exception cleanupException)
			{
				// The starter gets the failure of the start, which is the cause; the failure of the cleanup is recorded here.
				await LoggerBase.Write(
									Level.Error,
									CleanupAfterFailedStartEventId,
									$@"Cleanup after the failed start of the invoke failed. InvokeId: [{externalServiceClass.InvokeId:@invokeId}], StartFailure: [{ex.GetType().Name:@startFailure}]",
									cleanupException)
								.ConfigureAwait(false);
			}

			throw;
		}

		var resultTcs = new TaskCompletionSource();

		WaitAndCleanup(externalServiceClass, serviceScope, controller, resultTcs).Forget(TaskMonitor);

		return new ExternalServiceResult(resultTcs.Task);
	}

	private async ValueTask<IExternalServiceController> Start(IServiceProvider serviceProvider, InvokeId invokeId)
	{
		ExternalServiceCollection.Register(invokeId);

		var externalServiceController = await serviceProvider.GetRequiredService<IExternalServiceController>().ConfigureAwait(false);

		ExternalServiceCollection.SetController(invokeId, externalServiceController);

		return externalServiceController;
	}

	private IServiceScope CreateServiceScope(ExternalServiceClass externalServiceClass, IExternalServiceState state)
	{
		var scopes = _scopes;
		Infra.EnsureNotDisposed(scopes is not null, this);

		var serviceScope = ServiceScopeFactory.CreateScope(services =>
														   {
															   externalServiceClass.AddServices(services);
															   services.AddForwarding<IExternalServiceState>(_ => state);
														   });

		if (scopes.TryAdd(externalServiceClass.InvokeId, serviceScope))
		{
			return serviceScope;
		}

		serviceScope.Dispose();

		throw Infra.Fail<Exception>(Resources.Exception_MoreThanOneExternalServicesExecutingWithSameInvokeId);
	}

	/// <summary>
	///     Nothing to do if the invoke was cancelled or the manager disposed: that has unregistered it and disposed its
	///     scope.
	/// </summary>
	private async ValueTask Cleanup(InvokeId invokeId, IServiceScope serviceScope)
	{
		if (_scopes?.TryRemovePair(invokeId, serviceScope) == true)
		{
			ExternalServiceCollection.Unregister(invokeId);

			await serviceScope.DisposeAsync().ConfigureAwait(false);
		}
	}

	private async ValueTask WaitAndCleanup(ExternalServiceClass externalServiceClass,
										   IServiceScope serviceScope,
										   IExternalServiceController externalServiceController,
										   TaskCompletionSource resultTcs)
	{
		var stopwatch = Stopwatch.StartNew();
		var invokeId = externalServiceClass.InvokeId;
		Exception? exception = null;
		Exception? cleanupException = null;

		try
		{
			await externalServiceController.WaitForCompletion().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			exception = ex;
		}

		// Written here and not by the controller: that one lives in the scope of the invoke, where each invoke would build the enrichers of
		// its own logger. The failure of the service is a record of the controller; a suspended invoke ends here with its exception.
		await LoggerBase.Write(
							Level.Debug,
							EndedEventId,
							$@"Invoke ended. InvokeId: [{invokeId:@invokeId}], ServiceType: [{((IExternalServiceType)externalServiceClass).Type.ToLogString():@serviceType}], Exception: [{exception?.GetType().Name:@exceptionType}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
						.ConfigureAwait(false);

		try
		{
			await Cleanup(invokeId, serviceScope).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			cleanupException = ex;

			// Nobody reads the result of the invoke: ExternalServiceManager.Start drops it.
			await LoggerBase.Write(
								ex is OperationCanceledException ? Level.Debug : Level.Error,
								CleanupFailedEventId,
								$@"Cleanup of the invoke failed. InvokeId: [{invokeId:@invokeId}], ServiceType: [{((IExternalServiceType)externalServiceClass).Type.ToLogString():@serviceType}]",
								ex)
							.ConfigureAwait(false);
		}

		switch (exception, cleanupException)
		{
			case (null, null): resultTcs.SetResult(); break;

			case (OperationCanceledException ocx, null or OperationCanceledException): resultTcs.SetCanceled(ocx.CancellationToken); break;

			case (null, OperationCanceledException ocx): resultTcs.SetCanceled(ocx.CancellationToken); break;

			case (not null, null): resultTcs.SetException(exception); break;

			case (null, not null): resultTcs.SetException(cleanupException); break;

			case (not null, not null): resultTcs.SetException([exception, cleanupException]); break;
		}
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing && _scopes is { } scopes)
		{
			_scopes = null;

			while (scopes.TryTake(out var invokeId, out var serviceScope))
			{
				ExternalServiceCollection.Unregister(invokeId);

				serviceScope.Dispose();
			}
		}
	}

	/// <summary>
	///     Disposes the scope of every invoke, also when one of them fails: a scope that is left out keeps its service
	///     running.
	/// </summary>
	protected virtual async ValueTask DisposeAsyncCore()
	{
		if (_scopes is { } scopes)
		{
			List<Exception>? exceptions = null;

			_scopes = null;

			while (scopes.TryTake(out var invokeId, out var serviceScope))
			{
				try
				{
					ExternalServiceCollection.Unregister(invokeId);

					await serviceScope.DisposeAsync().ConfigureAwait(false);
				}
				catch (Exception ex)
				{
					exceptions ??= [];
					exceptions.Add(ex);
				}
			}

			if (exceptions is not null)
			{
				throw new AggregateException(exceptions);
			}
		}
	}
}
