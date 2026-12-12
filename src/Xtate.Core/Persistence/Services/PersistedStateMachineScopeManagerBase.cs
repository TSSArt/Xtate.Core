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

using Xtate.Class;
using Xtate.IoC;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>What the scope managers of persisted state machines have in common: how the host is suspended, and which machine they start.</summary>
public abstract class PersistedStateMachineScopeManagerBase : StateMachineScopeManager, IPersistedStateMachineScopeManager
{
	public required IHostSuspendControl HostSuspendControl { private get; [SetByIoC] init; }

#region Interface IPersistedStateMachineScopeManager

	public virtual async ValueTask SuspendAll()
	{
		HostSuspendControl.Suspend();

		var waitAll = WaitAll().AsTask();

		try
		{
			await waitAll.ConfigureAwait(false);
		}
		catch when (waitAll.Exception is { } ex)
		{
			ex.Handle(e => e is StateMachineSuspendedException);
		}
	}

#endregion

	/// <summary>Whether no state machine invoked this one: it is the root of its tree of state machines.</summary>
	protected static bool IsRoot(StateMachineClass stateMachineClass) => stateMachineClass is not IInvokedStateMachine;

	/// <summary>Whether the machine goes on from what was kept of it, rather than starting anew.</summary>
	protected static bool IsResumed(StateMachineClass stateMachineClass) => stateMachineClass is ResumedStateMachine;
}