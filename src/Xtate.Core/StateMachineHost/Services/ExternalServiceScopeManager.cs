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

using Xtate.IoC;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class ExternalServiceScopeManager : IExternalServiceScopeManager, IDisposable, IAsyncDisposable
{
	/// <summary>
	///     The scope of each running invoke. Whoever removes a scope from here, the cancel, the end of that invoke or the
	///     disposal, also unregisters the invoke: an invoke started again with the same id keeps its own registration.
	/// </summary>
	private ExtDictionary<InvokeId, IServiceScope>? _scopes = [];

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

		IExternalServiceController? controller = null;
		var resultTcs = new TaskCompletionSource();

		try
		{
			controller = await Start(serviceScope.ServiceProvider, externalServiceClass.InvokeId).WaitAsync(TaskMonitor, token).ConfigureAwait(false);

			return new ExternalServiceResult(resultTcs.Task);
		}
		finally
		{
			if (controller is not null)
			{
				WaitAndCleanup(externalServiceClass.InvokeId, serviceScope, controller, resultTcs).Forget(TaskMonitor);
			}
			else
			{
				await Cleanup(externalServiceClass.InvokeId, serviceScope).ConfigureAwait(false);
			}
		}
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

	private async ValueTask WaitAndCleanup(InvokeId invokeId,
										   IServiceScope serviceScope,
										   IExternalServiceController externalServiceController,
										   TaskCompletionSource resultTcs)
	{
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

		try
		{
			await Cleanup(invokeId, serviceScope).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			cleanupException = ex;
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

	protected virtual async ValueTask DisposeAsyncCore()
	{
		if (_scopes is { } scopes)
		{
			_scopes = null;

			while (scopes.TryTake(out var invokeId, out var serviceScope))
			{
				ExternalServiceCollection.Unregister(invokeId);

				await serviceScope.DisposeAsync().ConfigureAwait(false);
			}
		}
	}
}
