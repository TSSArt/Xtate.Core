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
using Xtate.StateMachineHost;

namespace Xtate.Persistence.Services;

/// <summary>
///     An invoke of a state machine in a tree that suspends itself. While the invoked service runs, the tree asks it
///     whether it may be suspended; a service that cannot tell keeps the tree in memory.
/// </summary>
[InstantiatedByIoC]
public class OnDemandExternalServiceController : PersistedExternalServiceController, ISuspendReadiness
{
	public required IStateMachineSessionId StateMachineSessionId { private get; [SetByIoC] init; }

	/// <summary>The tree of the machine that invokes: it is in memory, so it is in a tree.</summary>
	public required StateMachineTree StateMachineTree { private get; [SetByIoC] init; }

#region Interface ISuspendReadiness

	public bool CanSuspend() => ExternalService is ISuspendReadiness externalService && externalService.CanSuspend();

#endregion

	protected override async ValueTask Execute()
	{
		var sessionId = StateMachineSessionId.SessionId;
		var tree = StateMachineTree;
		var invokeId = ExternalServiceInvokeId.InvokeId;

		tree.InvokeStarted(sessionId, invokeId, this);

		try
		{
			await base.Execute().ConfigureAwait(false);
		}
		finally
		{
			tree.InvokeEnded(sessionId, invokeId);
		}
	}
}
