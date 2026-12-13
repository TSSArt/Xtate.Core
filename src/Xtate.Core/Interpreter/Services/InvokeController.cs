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
using Xtate.Interpreter.Internal;
using Xtate.Logging;
using Xtate.StateMachine;

namespace Xtate.Interpreter.Services;

public class InvokeController : IInvokeController
{
	private const int StartInvokeEventId = 11101;

	private const int CancelInvokeEventId = 11102;

	private const int EventForwardEventId = 11103;

	public required IExternalServiceManager ExternalServiceManager { private get; [SetByIoC] init; }

	public required ILogger<InvokeController> Logger { private get; [SetByIoC] init; }

	public required StateMachineRuntimeError StateMachineRuntimeError { private get; [SetByIoC] init; }

#region Interface IInvokeController

	public async ValueTask Start(InvokeData invokeData)
	{
		await Logger.Write(Level.Debug, StartInvokeEventId, $@"Start invoke. InvokeId: [{invokeData.InvokeId:@invokeId}]", invokeData).ConfigureAwait(false);

		try
		{
			await ExternalServiceManager.Start(invokeData).ConfigureAwait(false);
		}
		catch (Exception ex) when (!StateMachineRuntimeError.IsPlatformError(ex))
		{
			throw StateMachineRuntimeError.CommunicationError(ex);
		}
	}

	public async ValueTask Cancel(InvokeId invokeId, Exception? reason)
	{
		await Logger.Write(Level.Debug, CancelInvokeEventId, $@"Cancel invoke. InvokeId: [{invokeId:@invokeId}], Reason: [{reason?.GetType().Name:@reasonType}]", invokeId).ConfigureAwait(false);

		try
		{
			await ExternalServiceManager.Cancel(invokeId, reason).ConfigureAwait(false);
		}
		catch (Exception ex) when (!StateMachineRuntimeError.IsPlatformError(ex))
		{
			throw StateMachineRuntimeError.CommunicationError(ex);
		}
	}

	public async ValueTask Forward(InvokeId invokeId, IIncomingEvent incomingEvent)
	{
		await Logger.Write(
						Level.Trace, EventForwardEventId,
						$@"Forward event. TargetInvokeId: [{invokeId:@targetInvokeId}], SendId: [{incomingEvent.SendId:@sendId}], Name: '{incomingEvent.Name:@eventName}'",
						incomingEvent)
					.ConfigureAwait(false);

		try
		{
			await ExternalServiceManager.Forward(invokeId, incomingEvent).ConfigureAwait(false);
		}
		catch (Exception ex) when (!StateMachineRuntimeError.IsPlatformError(ex))
		{
			throw StateMachineRuntimeError.CommunicationError(ex);
		}
	}

#endregion
}
