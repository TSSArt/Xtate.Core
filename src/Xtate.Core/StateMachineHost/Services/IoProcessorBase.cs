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

using Xtate.Interpreter;
using Xtate.Security;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

public abstract class IoProcessorBase(FullUri ioProcessorId, FullUri? ioProcessorAlias = null) : IIoProcessor, IEventRouter
{
	public required IExternalServiceInvokeId? InvokeIdBase { private get; [SetByIoC] init; }

	public required IStateMachineSessionId SessionIdBase { private get; [SetByIoC] init; }

	public required SecurityContext SecurityContextBase { private get; [SetByIoC] init; }

	protected virtual FullUri? Target => field ??= CreateTarget();

#region Interface IEventRouter

	bool IEventRouter.IsInternalTarget(FullUri? target) => IsInternalTarget(target);

	ValueTask<IRouterEvent> IEventRouter.GetRouterEvent(IOutgoingEvent outgoingEvent, CancellationToken token) => GetRouterEvent(outgoingEvent, token);

	ValueTask IEventRouter.Dispatch(IRouterEvent routerEvent, CancellationToken token) => Dispatch(routerEvent, token);

	bool IEventRouter.CanHandle(FullUri? type) => CanHandle(type);

#endregion

#region Interface IIoProcessor

	FullUri? IIoProcessor.Target => Target;

	FullUri IIoProcessor.Id => ioProcessorId;

#endregion

	private FullUri? CreateTarget() => InvokeIdBase is not null and not IInvokedStateMachine ? CreateExternalServiceTarget(InvokeIdBase.InvokeId) : CreateStateMachineTarget(SessionIdBase.SessionId);

	protected virtual FullUri? CreateExternalServiceTarget(InvokeId invokeId) => null;

	protected virtual FullUri? CreateStateMachineTarget(SessionId sessionId) => null;

	protected virtual bool CanHandle(FullUri? type) => type == ioProcessorId || (type is not null && type == ioProcessorAlias);

	protected virtual bool IsInternalTarget(FullUri? target) => false;

	protected virtual bool IsParentSessionId(ServiceId? serviceId) => false;

	/// <summary>
	///     What the sender needs to send <paramref name="outgoingEvent" /> through this processor. The processor is taken to
	///     leave the process unless it says otherwise: <see cref="SecurityPermissions.SendExternalEvents" />. A processor that
	///     delivers inside the process returns <see cref="GetInProcessPermissions" /> of the target, or
	///     <see cref="SecurityPermissions.None" /> when it reaches no session at all.
	/// </summary>
	protected virtual SecurityPermissions GetRequiredPermissions(IOutgoingEvent outgoingEvent) => SecurityPermissions.SendExternalEvents;

	/// <summary>
	///     What the sender needs to send to <paramref name="targetServiceId" /> of this process: nothing for itself, its
	///     parent
	///     and a service it invoked; <see cref="SecurityPermissions.SendEventsToSessions" /> for any other session.
	/// </summary>
	protected SecurityPermissions GetInProcessPermissions(ServiceId? targetServiceId) =>
		targetServiceId is SessionId sessionId && !sessionId.Equals(SessionIdBase.SessionId) && !IsParentSessionId(sessionId) ? SecurityPermissions.SendEventsToSessions : SecurityPermissions.None;

	/// <summary>
	///     The refusal is raised when the event is sent, also for a delayed one, so the state machine gets
	///     <c>error.communication</c>.
	/// </summary>
	protected virtual ValueTask<IRouterEvent> GetRouterEvent(IOutgoingEvent outgoingEvent, CancellationToken token)
	{
		SecurityContextBase.Demand(GetRequiredPermissions(outgoingEvent));

		var targetServiceId = GetTargetServiceId(outgoingEvent);

		return new ValueTask<IRouterEvent>(
			new RouterEvent(outgoingEvent)
			{
				SenderServiceId = GetSenderServiceId(outgoingEvent),
				TargetServiceId = targetServiceId,
				InvokeId = IsParentSessionId(targetServiceId) ? InvokeIdBase?.InvokeId : null,
				OriginType = ioProcessorId,
				Origin = Target
			});
	}

	protected virtual ServiceId GetSenderServiceId(IOutgoingEvent outgoingEvent) => InvokeIdBase is not null and not IInvokedStateMachine ? InvokeIdBase.InvokeId : SessionIdBase.SessionId;

	protected virtual ServiceId? GetTargetServiceId(IOutgoingEvent outgoingEvent) => null;

	protected abstract ValueTask Dispatch(IRouterEvent routerEvent, CancellationToken token);
}
