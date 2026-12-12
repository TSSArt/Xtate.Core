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

namespace Xtate.Persistence.Services;

/// <summary>
///     Gives the scope of a state machine, and of a service it invokes, the tree of the machine and the suspend signal of
///     that tree. The machine is in its tree before anything of it is built.
/// </summary>
[InstantiatedByIoC]
public class StateMachineTreeGetter
{
	public required IStateMachineSessionId StateMachineSessionId { private get; [SetByIoC] init; }

	public required StateMachineTreeCollection StateMachineTreeCollection { private get; [SetByIoC] init; }

	[CalledByIoC]
	public StateMachineTree GetStateMachineTree() => StateMachineTreeCollection.Get(StateMachineSessionId.SessionId);

	[CalledByIoC]
	public ISuspendSignal GetSuspendSignal() => GetStateMachineTree().SuspendSignal;
}
