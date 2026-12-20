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

using Xtate.StateMachineHost;

namespace Xtate.Persistence;

public interface IPersistedStateMachineScopeManager : IStateMachineScopeManager
{
	/// <summary>
	///     Resumes the state machines the host kept. The host calls it at each start, once its I/O processor hosts run: not
	///     while this scope manager is created, because a resumed state machine asks for it. A state machine that was
	///     resumed already is not resumed again. A failure fails the start of the host; each implementation says what fails.
	/// </summary>
	ValueTask ResumeAll();

	ValueTask SuspendAll();
}
