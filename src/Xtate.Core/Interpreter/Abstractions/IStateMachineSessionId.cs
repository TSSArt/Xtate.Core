// Copyright © 2019-2027 Sergii Artemenko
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
///     The session id of the state machine of the scope. It is registered only in the scope of a state machine
///     (<see cref="Class.StateMachineClass" />) and in the scope of what it invokes, as a forwarding to an object
///     that exists already. A scope where no state machine runs has none: a service that may live there takes it as
///     optional.
/// </summary>
public interface IStateMachineSessionId
{
	SessionId SessionId { get; }

	/// <summary>The session of the root of its tree: of itself when no state machine invoked it.</summary>
	SessionId RootSessionId { get; }
}
