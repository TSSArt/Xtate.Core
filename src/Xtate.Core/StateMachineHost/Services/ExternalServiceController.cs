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

using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Scxml;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class ExternalServiceController : IExternalServiceController, IAsyncInitialization
{
	private const int ServiceFailedEventId = 14101;

	private const int SendErrorToParentFailedEventId = 14102;

	private const int DispatchDroppedEventId = 14103;

	private readonly AsyncInit<ExternalServiceController, Task> _execute = new(controller => new ValueTask<Task>(controller.Execute().AsTask()));

	public required IExternalService ExternalService { protected get; [SetByIoC] init; }

	public required DataConverter DataConverter { private get; [SetByIoC] init; }

	public required IExternalCommunication ExternalCommunication { private get; [SetByIoC] init; }

	public required ILogger<ExternalServiceController> LoggerBase { private get; [SetByIoC] init; }

	public required IExternalServiceInvokeId ExternalServiceInvokeId { protected get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_execute);

#endregion

#region Interface IExternalServiceController

	public ValueTask WaitForCompletion() => new(_execute);

	public virtual async ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token)
	{
		if (ExternalService is not IEventDispatcher eventDispatcher)
		{
			await LoggerBase.Write(
								Level.Debug,
								DispatchDroppedEventId,
								$@"Service does not take events, the event is dropped. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], ServiceType: [{ExternalService.GetType().Name:@serviceType}], EventName: [{incomingEvent.Name:@eventName}]")
							.ConfigureAwait(false);

			return;
		}

		if (incomingEvent is not IncomingEvent)
		{
			incomingEvent = new IncomingEvent(incomingEvent);
		}

		await eventDispatcher.Dispatch(incomingEvent, token).ConfigureAwait(false);
	}

#endregion

	protected virtual ValueTask<DataModelValue> GetResult() => ExternalService.GetResult();

	protected virtual async ValueTask Execute()
	{
		try
		{
			var result = await GetResult().ConfigureAwait(false);

			await SendResult(result).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			await HandleExecutionException(ex).ConfigureAwait(false);
		}
	}

	/// <summary>Tells the state machine that its invoke is done.</summary>
	protected virtual async ValueTask SendResult(DataModelValue result)
	{
		var sendStatus = await ExternalCommunication.TrySend(CreateEventFromResult(result)).ConfigureAwait(false);
		Infra.Assert(sendStatus == SendStatus.Sent);
	}

	protected virtual async ValueTask HandleExecutionException(Exception exception)
	{
		// The failure of the service, a refused permission included, reaches the machine as an error.invoke event. The machine may ignore it,
		// so it is recorded here. A cancelled service, or an invoked state machine that was told to end, is the end of its invoke, not a failure.
		var level = exception is OperationCanceledException or StateMachineDestroyedException { IsRequested: true } ? Level.Debug : Level.Warning;

		await LoggerBase.Write(
							level,
							ServiceFailedEventId,
							$@"Invoke failed. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], ServiceType: [{ExternalService.GetType().Name:@serviceType}], ExceptionType: [{exception.GetType().Name:@exceptionType}]",
							exception)
						.ConfigureAwait(false);

		try
		{
			var outgoingEvent = CreateEventFromException(exception);
			var sendStatus = await ExternalCommunication.TrySend(outgoingEvent).ConfigureAwait(false);
			Infra.Assert(sendStatus == SendStatus.Sent);
		}
		catch (Exception ex)
		{
			// The send fails on the token of an invoke that was cancelled too: that is not a fault.
			await LoggerBase.Write(
								ex is OperationCanceledException ? Level.Debug : Level.Error,
								SendErrorToParentFailedEventId,
								$@"The failure of the invoke is not delivered to the parent. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], ServiceType: [{ExternalService.GetType().Name:@serviceType}]",
								ex)
							.ConfigureAwait(false);
		}
	}

	private EventEntity CreateEventFromResult(DataModelValue result) =>
		new() { Name = EventName.GetDoneInvokeName(ExternalServiceInvokeId.InvokeId), Data = result, Type = Const.ScxmlIoProcessorId, Target = Const.ParentTarget };

	private EventEntity CreateEventFromException(Exception ex) =>
		new() { Name = EventName.GetErrorInvokeName(ExternalServiceInvokeId.InvokeId), Data = DataConverter.FromException(ex), Type = Const.ScxmlIoProcessorId, Target = Const.ParentTarget };
}
