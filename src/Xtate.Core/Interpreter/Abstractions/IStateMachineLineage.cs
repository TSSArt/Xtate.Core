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

namespace Xtate.Interpreter;

/// <summary>
///     The session ids of a state machine and of the machines above it: the machine itself first, then the machine that
///     invoked it, and so on up to the root. A machine started by the host or by <c>&lt;start&gt;</c> is a root. The
///     engine
///     builds it when it creates the machine and again when it resumes it; the services that work for the machine read it
///     from its scope, so a machine cannot claim another place in the tree.
/// </summary>
public interface IStateMachineLineage
{
	IReadOnlyList<SessionId> Lineage { get; }
}
