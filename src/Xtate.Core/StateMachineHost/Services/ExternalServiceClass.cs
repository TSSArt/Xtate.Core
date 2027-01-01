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

using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Scxml;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class ExternalServiceClass(
	InvokeData invokeData,
	IEventDispatcher eventDispatcher,
	IStateMachineSessionId stateMachineSessionId,
	IStateMachineLocation stateMachineLocation,
	ICaseSensitivity caseSensitivity,
	IEventScheduler eventScheduler,
	IStateMachineInvokeData stateMachineInvokeData,
	IStateMachineRuntimeData stateMachineRuntimeData)
	: IExternalServiceInvokeId,
	  IExternalServiceType,
	  IExternalServiceSource,
	  IExternalServiceParameters,
	  ICaseSensitivity,
	  IStateMachineSessionId,
	  IStateMachineLocation,
	  IParentEventDispatcher,
	  IParentStateMachineSessionId
{
	private FullUri? _origin;

#region Interface ICaseSensitivity

	bool ICaseSensitivity.CaseInsensitive { get; } = caseSensitivity.CaseInsensitive;

#endregion

#region Interface IEventDispatcher

	/// <summary>
	///     Dispatches the event to the parent session.
	/// </summary>
	/// <param name="incomingEvent"></param>
	/// <param name="token"></param>
	/// <returns></returns>
	ValueTask IEventDispatcher.Dispatch(IIncomingEvent incomingEvent, CancellationToken token)
	{
		var origin = _origin ??= new FullUri(Const.ScxmlIoProcessorInvokeIdPrefix + invokeData.InvokeId.Value);

		var evt = new IncomingEvent(incomingEvent) { Type = EventType.External, OriginType = invokeData.Type, Origin = origin, InvokeId = invokeData.InvokeId };

		return eventDispatcher.Dispatch(evt, token);
	}

#endregion

#region Interface IExternalServiceInvokeId

	public InvokeId InvokeId => invokeData.InvokeId;

#endregion

#region Interface IExternalServiceParameters

	DataModelValue IExternalServiceParameters.Parameters { get; } = invokeData.Parameters;

#endregion

#region Interface IExternalServiceSource

	Uri? IExternalServiceSource.Source => invokeData.Source;

	string? IExternalServiceSource.RawContent => invokeData.RawContent;

	DataModelValue IExternalServiceSource.Content => invokeData.Content;

#endregion

#region Interface IExternalServiceType

	FullUri IExternalServiceType.Type => invokeData.Type;

#endregion

#region Interface IParentStateMachineSessionId

	SessionId IParentStateMachineSessionId.ParentSessionId { get; } = stateMachineSessionId.SessionId;

#endregion

#region Interface IStateMachineLocation

	Uri? IStateMachineLocation.Location { get; } = stateMachineLocation.Location;

#endregion

#region Interface IStateMachineSessionId

	SessionId IStateMachineSessionId.SessionId { get; } = stateMachineSessionId.SessionId;

	SessionId IStateMachineSessionId.RootSessionId { get; } = stateMachineSessionId.RootSessionId;

#endregion

	public virtual void AddServices(IServiceCollection services)
	{
		Func<IServiceProvider, ExternalServiceClass> self = _ => this;

		services.AddForwarding<IStateMachineSessionId>(self);
		services.AddForwarding<IStateMachineLocation>(self);
		services.AddForwarding<ICaseSensitivity>(self);
		services.AddForwarding<IExternalServiceInvokeId>(self);
		services.AddForwarding<IExternalServiceType>(self);
		services.AddForwarding<IExternalServiceSource>(self);
		services.AddForwarding<IExternalServiceParameters>(self);
		services.AddForwarding<IParentEventDispatcher>(self);
		services.AddForwarding<IParentStateMachineSessionId>(self);

		services.AddForwarding<IEventScheduler>(_ => eventScheduler);

		// The services of the invoke work for the machine that invokes them: they read and set its invoke data and runtime data, not copies.
		services.AddForwarding<IStateMachineInvokeData>(_ => stateMachineInvokeData);
		services.AddForwarding<IStateMachineRuntimeData>(_ => stateMachineRuntimeData);
		services.AddConstant<IStateMachineContext?>(null);
	}
}
