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

using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Persistence;

/// <summary>
///     The trees of state machines of a host whose machines are in memory only while they have work: what
///     <see cref="IStateMachineDirectory" />, <see cref="ISuspendedEventScheduler" /> and the collection of the
///     machines in memory (<see cref="Services.OnDemandStateMachineCollection" />) ask of this host. A tree is
///     resumed by its root (<see cref="IStateMachineDirectory.FindRoot" /> tells which that is).
/// </summary>
public interface IOnDemandStateMachineScopeManager : IPersistedStateMachineScopeManager
{
	/// <summary>
	///     Has the tree of the root in memory of this host when it returns: it resumes the suspended tree, unless it is
	///     here already or somebody else is just resuming it.
	/// </summary>
	/// <exception cref="StateMachineInAnotherHostException">The tree is in memory of another host.</exception>
	/// <exception cref="EventRefusedException">
	///     The previous stay of the tree in memory is not over yet, or the host is being suspended: ask again later.
	/// </exception>
	ValueTask ResumeTree(SessionId rootSessionId);

	/// <summary>
	///     Gives a delayed event back to the state machine that handed it over (
	///     <see cref="ISuspendedEventScheduler.TakeOver" />):
	///     its time has come, and the machine sends it. The tree of the machine is resumed first.
	/// </summary>
	/// <exception cref="StateMachineInAnotherHostException">The tree is in memory of another host.</exception>
	/// <exception cref="EventRefusedException">
	///     The state machine is not in memory yet, though its root is, or its tree is being suspended: ask again later.
	/// </exception>
	ValueTask ReturnDueEvent(SessionId rootSessionId,
							 SessionId sessionId,
							 PersistedScheduledEvent scheduledEvent,
							 CancellationToken token);

	/// <summary>
	///     Suspends the tree of the state machine of the session, ready or not, and waits until it left the memory. A
	///     session that is not in memory of this host has nothing to suspend.
	/// </summary>
	ValueTask SuspendTree(SessionId sessionId);
}
