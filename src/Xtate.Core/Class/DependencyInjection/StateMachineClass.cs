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

using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.StateMachine;

namespace Xtate.Class;

public abstract class StateMachineClass : IStateMachineSessionId, IStateMachineArguments, IStateMachineHostData, IStateMachineLineage, IStateMachineLocation
{
	private readonly DataModelValue _arguments;

	private readonly DataModelValue _hostData;

	private readonly Uri? _location;

	private readonly IReadOnlyList<SessionId> _parentLineage = [];

	private IReadOnlyList<SessionId>? _lineage;

	public Uri Location
	{
		init => _location = value;
	}

	public DataModelValue Arguments
	{
		init => _arguments = value;
	}

	/// <summary>
	///     The host data of the machine (<see cref="IStateMachineHostData" />): an object or undefined. Stored as a constant
	///     copy.
	///     Whoever creates the class sets it; the engine gives an invoked or started machine the host data of its parent.
	/// </summary>
	public DataModelValue HostData
	{
		init => _hostData = StateMachineHostData.Combine(value, DataModelValue.Undefined);
	}

	/// <summary>
	///     The lineage of the machine that invokes this one (<see cref="IStateMachineLineage" />); empty for a root. The
	///     engine
	///     sets it for a machine it invokes.
	/// </summary>
	public IReadOnlyList<SessionId> ParentLineage
	{
		init => _parentLineage = value ?? [];
	}

#region Interface IStateMachineArguments

	DataModelValue IStateMachineArguments.Arguments => _arguments;

#endregion

#region Interface IStateMachineHostData

	DataModelValue IStateMachineHostData.HostData => _hostData;

#endregion

#region Interface IStateMachineLineage

	IReadOnlyList<SessionId> IStateMachineLineage.Lineage => _lineage ??= [SessionId, .. _parentLineage];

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

#endregion

	public virtual void AddServices(IServiceCollection services)
	{
		Func<IServiceProvider, StateMachineClass> self = _ => this;

		services.AddForwarding<IStateMachineSessionId>(self);
		services.AddForwarding<IStateMachineArguments>(self);
		services.AddForwarding<IStateMachineHostData>(self);
		services.AddForwarding<IStateMachineLineage>(self);
		services.AddForwarding<IStateMachineLocation>(self);
	}
}
