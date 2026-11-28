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

using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.IoProcessors.NamedPipe.Services;

[InstantiatedByIoC]
public class NamedPipeIoProcessor() : IoProcessorBase(ioProcessorId: @"http://www.w3.org/TR/scxml/#NamedPipeEventProcessor", ioProcessorAlias: @"net.pipe")
{
	public required NamedPipeController NamedPipeController { private get; [SetByIoC] init; }

	public required IInternalEventDispatcher<NamedPipeIoProcessor> InternalEventDispatcher { private get; [SetByIoC] init; }

	/// <summary>
	///     A target of this process is delivered inside the process; any other needs
	///     <see cref="SecurityPermissions.SendExternalEvents" />.
	/// </summary>
	protected override SecurityPermissions GetRequiredPermissions(IOutgoingEvent outgoingEvent) =>
		outgoingEvent.Target is { } target && NamedPipeController.TryParseTarget(target, out var host, out var name, out var serviceId) && host is null && name is null
			? GetInProcessPermissions(serviceId)
			: SecurityPermissions.SendExternalEvents;

	protected override ValueTask Dispatch(IRouterEvent routerEvent, CancellationToken token)
	{
		Infra.Assert(routerEvent.DelayMs == 0);

		if (routerEvent.Target is not { } target)
		{
			throw new ProcessorException(Resources.Exception_TargetIsNotDefined);
		}

		if (!NamedPipeController.TryParseTarget(target, out var host, out var name, out var serviceId))
		{
			throw new ProcessorException(Resources.Exception_InvalidTargetFormat);
		}

		if (host is null && name is null)
		{
			return InternalEventDispatcher.Dispatch(serviceId, routerEvent, token);
		}

		return NamedPipeController.SendEvent(host, name, serviceId, routerEvent, token);
	}

	protected override FullUri CreateExternalServiceTarget(InvokeId invokeId) => NamedPipeController.ToInvokeTarget(invokeId);

	protected override FullUri CreateStateMachineTarget(SessionId sessionId) => NamedPipeController.ToSessionTarget(sessionId);
}
