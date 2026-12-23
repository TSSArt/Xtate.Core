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

namespace Xtate.Persistence;

public interface ITransactionalStorage : IStorage, IAsyncDisposable
{
	/// <summary>
	///     Makes the changes made since the last check point durable, all of them or none. When it fails, they stay changes
	///     of the storage, and the next check point writes them.
	/// </summary>
	ValueTask CheckPoint(int level);

	/// <summary>
	///     Asks the storage to give back the room of overwritten and removed values. A request at a stable state, after a
	///     check point of level 0: the storage decides whether the garbage is worth a rewrite.
	/// </summary>
	ValueTask Shrink();
}
