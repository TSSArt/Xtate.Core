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
using Xtate.Persistence.Services;

namespace Xtate.Persistence;

public interface IStateMachinePersistenceContext : IStateMachineContext
{
	Bucket GetStateBucket();

	/// <summary>
	///     The outcome of the external event read last is in the state of the machine: the next check point records the
	///     event as processed.
	/// </summary>
	void ExternalEventRecorded();

	ValueTask CheckPoint(int level);

	ValueTask Shrink();
}
