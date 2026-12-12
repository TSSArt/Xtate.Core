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
using Xtate.IoC.Tools;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>
///     The state machines in memory of a host that keeps them only while they have work. An event for a state machine
///     that is not here resumes the tree of the machine first: the directory (<see cref="IStateMachineDirectory" />)
///     says which root that is. An event for a session the directory does not
///     know goes to the dead letters, as an event for a session that never was.
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineCollection : StateMachineCollection
{
	public required Deferred<IOnDemandStateMachineScopeManager> ScopeManager { private get; [SetByIoC] init; }

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	/// <exception cref="EventRefusedException">
	///     The host is being suspended and resumes nothing, or the state machine is not in memory yet, though its root is:
	///     the sender sends the event again.
	/// </exception>
	/// <exception cref="StateMachineInAnotherHostException">
	///     The tree of the state machine is in memory of another host: the event belongs there.
	/// </exception>
	protected override async ValueTask DispatchToAbsent(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		if (await StateMachineDirectory.FindRoot(sessionId).ConfigureAwait(false) is not { } rootSessionId)
		{
			await base.DispatchToAbsent(sessionId, incomingEvent, token).ConfigureAwait(false);

			return;
		}

		var scopeManager = await ScopeManager().ConfigureAwait(false);

		await scopeManager.ResumeTree(rootSessionId).ConfigureAwait(false);

		if (!await TryDispatch(sessionId, incomingEvent, token).ConfigureAwait(false))
		{
			throw new EventRefusedException(Resources.Exception_StateMachineIsNotInMemory);
		}
	}
}
