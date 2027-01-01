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
using Xtate.Persistence;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate;

[InstantiatedByIoC]
public class XtateApplication(IServiceProvider serviceProvider) : IAsyncInitialization, IAsyncDisposable, IDisposable
{
	private readonly AsyncInit<XtateApplication, IStateMachineHost> _asyncHostInit = new(app => app.StartHost());

	/// <summary>The started host until it is stopped or suspended.</summary>
	private IStateMachineHost? _runningHost;

	/// <summary>
	///     Whether the state machines are persisted, so that <see cref="Suspend" /> can leave them to the next process.
	/// </summary>
	public bool CanSuspend => _asyncHostInit.Value is IPersistedStateMachineHost;

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_asyncHostInit);

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

	private async ValueTask<IStateMachineHost> StartHost()
	{
		var stateMachineHost = await serviceProvider.GetRequiredService<IStateMachineHost>().ConfigureAwait(false);

		await stateMachineHost.Start().ConfigureAwait(false);

		_runningHost = stateMachineHost;

		return stateMachineHost;
	}

	public async ValueTask Stop()
	{
		await _asyncHostInit.Value.Stop().ConfigureAwait(false);

		_runningHost = null;
	}

	public async ValueTask Suspend()
	{
		if (_asyncHostInit.Value is not IPersistedStateMachineHost host)
		{
			throw new InvalidOperationException(Resources.Exception_SuspendIsNotSupported);
		}

		await host.Suspend().ConfigureAwait(false);

		_runningHost = null;
	}

	/// <summary>
	///     Completes when the server that runs the program, such as IIS, asks it to stop. The program then ends the
	///     application: with <see cref="Suspend" /> when the state machines are persisted and the next process resumes
	///     them, otherwise with <see cref="Stop" />, which destroys them and their persisted state. In IIS it also
	///     completes when the program itself stops the application. Without such a server it never completes.
	/// </summary>
	public async Task WaitForStopRequest()
	{
		var stopRequest = await serviceProvider.GetRequiredService<StopRequest>().ConfigureAwait(false);

		await stopRequest.Wait().ConfigureAwait(false);
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			Disposer.Dispose(serviceProvider);
		}
	}

	protected virtual async ValueTask DisposeAsyncCore()
	{
		try
		{
			// Neither stopped nor suspended. The container closes the storages without waiting for the state machines, so persisted
			// ones are suspended before it; the container ends the others.
			if (_runningHost is IPersistedStateMachineHost host)
			{
				_runningHost = null;

				await host.Suspend().ConfigureAwait(false);
			}
		}
		finally
		{
			await Disposer.DisposeAsync(serviceProvider).ConfigureAwait(false);
		}
	}

	public static ValueTask<XtateApplication> Start() => CreateBuilder().Start();

	public static XtateApplicationBuilder CreateBuilder() => new();

	/// <summary>Logger that writes through the logging configured for this application.</summary>
	public ValueTask<ILogger<TSource>> GetLogger<TSource>() => serviceProvider.GetRequiredService<ILogger<TSource>>();

	public StateMachineFluentBuilder.StateMachineFluentBuilder CreateStateMachineBuilder() => serviceProvider.GetRequiredServiceSync<StateMachineFluentBuilder.StateMachineFluentBuilder>();

	private ValueTask<IStateMachineScopeManager> GetStateMachineScopeManager() => serviceProvider.GetRequiredService<IStateMachineScopeManager>();

	// The securityContext parameter of the methods below: the permissions the state machine runs with. Not given, it is
	// SecurityContext.Restricted: the machine reaches nothing outside the process and no other state machine by itself.
	// SecurityContext.Standard reaches outside the process; SecurityContext.FullAccess is a trusted machine, with the
	// permissions of the host. SecurityContext.Create gives any other set.
	// The hostData parameter: the host data of the machine (an object, IStateMachineHostData, _x.host). Every machine it
	// invokes or starts inherits it, and the machine itself cannot change it.
	// The configureOptions parameter: options for this machine alone, on top of XtateApplicationOptions. The machines it
	// invokes are persisted as it is. Persistence that is off for the application cannot be turned on here.

	public async ValueTask<DataModelValue> ExecuteStateMachine(IStateMachine stateMachine,
															   DataModelValue arguments = default,
															   SessionId? sessionId = null,
															   Uri? location = null,
															   SecurityContext? securityContext = null,
															   DataModelValue hostData = default,
															   Action<StateMachineOptions.StateMachineOptions>? configureOptions = null)
	{
		var stateMachineClass = new RuntimeStateMachine(stateMachine) { SessionId = sessionId!, Location = location!, Arguments = arguments, HostData = hostData };

		return await Execute(stateMachineClass, securityContext, configureOptions).ConfigureAwait(false);
	}

	public async ValueTask<StateMachineResult> StartStateMachine(IStateMachine stateMachine,
																 DataModelValue arguments = default,
																 SessionId? sessionId = null,
																 Uri? location = null,
																 SecurityContext? securityContext = null,
																 DataModelValue hostData = default,
																 Action<StateMachineOptions.StateMachineOptions>? configureOptions = null)
	{
		var stateMachineClass = new RuntimeStateMachine(stateMachine) { SessionId = sessionId!, Location = location!, Arguments = arguments, HostData = hostData };

		return await Start(stateMachineClass, securityContext, configureOptions).ConfigureAwait(false);
	}

	public async ValueTask<DataModelValue> ExecuteStateMachine(Uri location,
															   DataModelValue arguments = default,
															   SessionId? sessionId = null,
															   SecurityContext? securityContext = null,
															   DataModelValue hostData = default,
															   Action<StateMachineOptions.StateMachineOptions>? configureOptions = null)
	{
		var stateMachineClass = new LocationStateMachine(location) { SessionId = sessionId!, Arguments = arguments, HostData = hostData };

		return await Execute(stateMachineClass, securityContext, configureOptions).ConfigureAwait(false);
	}

	public async ValueTask<StateMachineResult> StartStateMachine(Uri location,
																 DataModelValue arguments = default,
																 SessionId? sessionId = null,
																 SecurityContext? securityContext = null,
																 DataModelValue hostData = default,
																 Action<StateMachineOptions.StateMachineOptions>? configureOptions = null)
	{
		var stateMachineClass = new LocationStateMachine(location) { SessionId = sessionId!, Arguments = arguments, HostData = hostData };

		return await Start(stateMachineClass, securityContext, configureOptions).ConfigureAwait(false);
	}

	public async ValueTask<DataModelValue> ExecuteStateMachine(string scxml,
															   DataModelValue arguments = default,
															   SessionId? sessionId = null,
															   Uri? location = null,
															   SecurityContext? securityContext = null,
															   DataModelValue hostData = default,
															   Action<StateMachineOptions.StateMachineOptions>? configureOptions = null)
	{
		var stateMachineClass = new ScxmlStringStateMachine(scxml) { SessionId = sessionId!, Location = location!, Arguments = arguments, HostData = hostData };

		return await Execute(stateMachineClass, securityContext, configureOptions).ConfigureAwait(false);
	}

	public async ValueTask<StateMachineResult> StartStateMachine(string scxml,
																 DataModelValue arguments = default,
																 SessionId? sessionId = null,
																 Uri? location = null,
																 SecurityContext? securityContext = null,
																 DataModelValue hostData = default,
																 Action<StateMachineOptions.StateMachineOptions>? configureOptions = null)
	{
		var stateMachineClass = new ScxmlStringStateMachine(scxml) { SessionId = sessionId!, Location = location!, Arguments = arguments, HostData = hostData };

		return await Start(stateMachineClass, securityContext, configureOptions).ConfigureAwait(false);
	}

	private async ValueTask<DataModelValue> Execute(StateMachineClass stateMachineClass, SecurityContext? securityContext, Action<StateMachineOptions.StateMachineOptions>? configureOptions)
	{
		var stateMachineScopeManager = await GetStateMachineScopeManager().ConfigureAwait(false);

		if (configureOptions is not null)
		{
			stateMachineClass.Configure(configureOptions);
		}

		return await stateMachineScopeManager.Execute(stateMachineClass, securityContext ?? SecurityContext.Restricted).ConfigureAwait(false);
	}

	private async ValueTask<StateMachineResult> Start(StateMachineClass stateMachineClass, SecurityContext? securityContext, Action<StateMachineOptions.StateMachineOptions>? configureOptions)
	{
		var stateMachineScopeManager = await GetStateMachineScopeManager().ConfigureAwait(false);

		if (configureOptions is not null)
		{
			stateMachineClass.Configure(configureOptions);
		}

		return await stateMachineScopeManager.Start(stateMachineClass, securityContext ?? SecurityContext.Restricted).ConfigureAwait(false);
	}

	public async ValueTask DestroyStateMachine(SessionId sessionId)
	{
		var stateMachineScopeManager = await GetStateMachineScopeManager().ConfigureAwait(false);

		await stateMachineScopeManager.Destroy(sessionId).ConfigureAwait(false);
	}
}
