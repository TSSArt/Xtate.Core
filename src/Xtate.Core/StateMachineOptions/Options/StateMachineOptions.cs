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
using Xtate.Persistence;

namespace Xtate.StateMachineOptions;

[InstantiatedByIoC]
public class StateMachineOptions
{
	public PersistenceLevel PersistenceLevel { get; set; } = PersistenceLevel.None;

	public UnhandledErrorBehaviour UnhandledErrorBehaviour { get; set; } = UnhandledErrorBehaviour.DestroyStateMachine;

	public TimeSpan DestroyOnIdleTimeout { get; set; } = Timeout.InfiniteTimeSpan;

	/// <summary>
	///     How long a tree of state machines stays in memory with no work before it is suspended: zero suspends it at
	///     once, <see cref="Timeout.InfiniteTimeSpan" /> never.
	/// </summary>
	public TimeSpan SuspendOnIdleTimeout { get; set; } = Timeout.InfiniteTimeSpan;

	public bool XIncludeAllowed { get; set; } = false;

	public int XIncludeMaxNestingLevel { get; set; } = 16;
}
