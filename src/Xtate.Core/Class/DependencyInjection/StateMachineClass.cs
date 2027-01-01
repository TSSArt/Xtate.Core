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

using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options.DependencyInjection;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Class;

public abstract class StateMachineClass : IStateMachineSessionId, IStateMachineArguments, IStateMachineHostData, IStateMachineInheritedInvokeData, IStateMachineLocation
{
	private readonly DataModelValue _arguments;

	private readonly DataModelValue _hostData;

	private readonly DataModelValue _invokeData;

	private readonly Uri? _location;

	private readonly IStateMachineRuntimeData? _runtimeData;

	private Action<IServiceCollection>? _configureOptions;

	public Uri Location
	{
		init => _location = value;
	}

	public DataModelValue Arguments
	{
		init => _arguments = value;
	}

	/// <summary>
	///     The host data of the machine (<see cref="IStateMachineHostData" />): an object or undefined. Stored as a
	///     constant copy. Whoever creates the class sets it; the engine gives an invoked or started machine the host data
	///     of its parent.
	/// </summary>
	public DataModelValue HostData
	{
		init => _hostData = StateMachineHostData.Combine(value, DataModelValue.Undefined);
	}

	/// <summary>
	///     The invoke data the machine starts with (<see cref="IStateMachineInvokeData" />): the engine sets the invoke data
	///     of the machine that invokes this one; undefined for a root.
	/// </summary>
	public DataModelValue InvokeData
	{
		init => _invokeData = value;
	}

	/// <summary>
	///     The runtime data the machine works on (<see cref="IStateMachineRuntimeData" />): the engine sets the object of the
	///     machine that invokes this one; none for a machine started by the host or by <c>&lt;start&gt;</c>, which gets a new
	///     one.
	/// </summary>
	public IStateMachineRuntimeData? RuntimeData
	{
		init => _runtimeData = value;
	}

#region Interface IStateMachineArguments

	DataModelValue IStateMachineArguments.Arguments => _arguments;

#endregion

#region Interface IStateMachineHostData

	DataModelValue IStateMachineHostData.HostData => _hostData;

#endregion

#region Interface IStateMachineInheritedInvokeData

	DataModelValue IStateMachineInheritedInvokeData.InheritedInvokeData => _invokeData;

#endregion

#region Interface IStateMachineLocation

	Uri? IStateMachineLocation.Location => _location;

#endregion

#region Interface IStateMachineSessionId

	public SessionId SessionId
	{
		get => field ??= SessionId.New();
		init;
	}

	SessionId IStateMachineSessionId.RootSessionId => this is IInvokedStateMachine invoked ? invoked.RootSessionId : SessionId;

#endregion

	/// <summary>
	///     Sets options for this machine alone, on top of what the host has set. Called before the machine is started:
	///     later it has no effect.
	/// </summary>
	public void Configure<TOptions>(Action<TOptions> setOptions) => _configureOptions += services => services.Configure(setOptions);

	public virtual void AddServices(IServiceCollection services)
	{
		_configureOptions?.Invoke(services);

		Func<IServiceProvider, StateMachineClass> self = _ => this;

		services.AddForwarding<IStateMachineSessionId>(self);
		services.AddForwarding<IStateMachineArguments>(self);
		services.AddForwarding<IStateMachineHostData>(self);
		services.AddForwarding<IStateMachineInheritedInvokeData>(self);
		services.AddForwarding<IStateMachineLocation>(self);

		if (_runtimeData is { } runtimeData)
		{
			services.AddForwarding<IStateMachineRuntimeData>(_ => runtimeData);
		}
	}
}
