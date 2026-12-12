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

namespace Xtate.Persistence.Services;

/// <summary>
///     The invoke of a state machine in a tree that suspends itself: it answers for the machine it runs. Before that
///     machine is in memory, and after it left, the invoke has work to do.
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineExternalService : PersistedStateMachineExternalService, ISuspendReadiness
{
	/// <summary>The tree of the machine that invokes: the invoked machine enters the same tree.</summary>
	public required StateMachineTree StateMachineTree { private get; [SetByIoC] init; }

#region Interface ISuspendReadiness

	public bool CanSuspend() => StateMachineTree.CanSuspend(SessionId);

#endregion
}
