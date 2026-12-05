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
using Xtate.Interpreter;
using Xtate.IoC.Tools;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

public class ExternalServiceManager : IExternalServiceManager
{
	public required IExternalServiceCollection ExternalServiceCollection { private get; [SetByIoC] init; }

	public required IExternalServiceScopeManager ExternalServiceScopeManager { private get; [SetByIoC] init; }

	public required Func<InvokeData, ValueTask<ExternalServiceClass>> ExternalServiceClassFactory { private get; [SetByIoC] init; }

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

#region Interface IExternalServiceManager

	public ValueTask Forward(InvokeId invokeId, IIncomingEvent incomingEvent) => ExternalServiceCollection.Dispatch(invokeId, incomingEvent, DisposeToken);

	public async ValueTask Start(InvokeData invokeData)
	{
		var externalServiceClass = await ExternalServiceClassFactory(invokeData).ConfigureAwait(false);

		await ExternalServiceScopeManager.Start(externalServiceClass, DisposeToken).ConfigureAwait(false);
	}

	public ValueTask Cancel(InvokeId invokeId, Exception? reason) => ExternalServiceScopeManager.Cancel(invokeId, reason, DisposeToken);

#endregion
}
