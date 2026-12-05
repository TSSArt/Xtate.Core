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
using Xtate.DataTypes;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost.Services;

namespace Xtate.StateMachineHost;

public interface IStateMachineScopeManager
{
	/// <summary>
	///     Starts the state machine with the permissions of <paramref name="securityContext" />: its scope, and the scope of
	///     everything it invokes, holds that context.
	/// </summary>
	ValueTask<StateMachineResult> Start(StateMachineClass stateMachineClass, SecurityContext securityContext);

	/// <summary>Starts the state machine as <see cref="Start" /> does and waits for its result.</summary>
	ValueTask<DataModelValue> Execute(StateMachineClass stateMachineClass, SecurityContext securityContext);

	ValueTask Destroy(SessionId sessionId, Exception? reason = null);

	ValueTask DestroyAll(Exception? reason = null);

	ValueTask Terminate(SessionId sessionId);

	ValueTask WaitAll();
}
