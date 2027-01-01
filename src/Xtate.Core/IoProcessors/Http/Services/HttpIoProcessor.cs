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

using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.IoProcessors.Http.Services;

public class HttpIoProcessor() : IoProcessorBase(ioProcessorId: @"http://www.w3.org/TR/scxml/#BasicHTTPEventProcessor", ioProcessorAlias: @"http")
{
	public required HttpController HttpController { private get; [SetByIoC] init; }

	public required IInternalEventDispatcher<HttpIoProcessor> InternalEventDispatcher { private get; [SetByIoC] init; }

	/// <summary>
	///     A target of this host is delivered inside the process; any other needs
	///     <see cref="SecurityPermissions.SendExternalEvents" />.
	/// </summary>
	protected override SecurityPermissions GetRequiredPermissions(IOutgoingEvent outgoingEvent) =>
		outgoingEvent.Target is { } target && HttpController.TryMatchTarget(target, out var serviceId) ? GetInProcessPermissions(serviceId) : SecurityPermissions.SendExternalEvents;

	protected override ValueTask Dispatch(IRouterEvent routerEvent, CancellationToken token)
	{
		if (routerEvent.Target is not { } target)
		{
			throw new ProcessorException(Resources.Exception_TargetIsNotDefined);
		}

		if (HttpController.TryMatchTarget(target, out var serviceId))
		{
			return DispatchInProcess(serviceId, target, routerEvent, token);
		}

		return HttpController.SendEvent(target, routerEvent, token);
	}

	/// <summary>A state machine that is in memory of another host gets the event there.</summary>
	private async ValueTask DispatchInProcess(ServiceId serviceId,
											  Uri target,
											  IRouterEvent routerEvent,
											  CancellationToken token)
	{
		try
		{
			await InternalEventDispatcher.Dispatch(serviceId, routerEvent, token).ConfigureAwait(false);
		}
		catch (StateMachineInAnotherHostException ex) when (HttpController.GetTargetInAnotherHost(ex, target) is { } targetInAnotherHost)
		{
			await HttpController.SendEvent(targetInAnotherHost, routerEvent, token).ConfigureAwait(false);
		}
	}

	protected override FullUri CreateExternalServiceTarget(InvokeId invokeId) => HttpController.ToInvokeTarget(invokeId);

	protected override FullUri CreateStateMachineTarget(SessionId sessionId) => HttpController.ToSessionTarget(sessionId);
}
