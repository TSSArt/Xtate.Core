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

namespace Xtate.Persistence;

/// <summary>
///     Gives out the storages of the host and of its state machines; what a state machine keeps is in a partition of
///     its own. One that several hosts share lets only the host that
///     claimed a state machine last read, write and remove what the machine keeps: a check point or a removal by any
///     other host fails with <see cref="StorageLockedException" /> too, also in a storage given out before.
/// </summary>
public interface IStorageProvider
{
	/// <summary>The storage with the key in the partition, or in a section of it.</summary>
	/// <param name="partition">
	///     The partition of a tree of state machines; <see langword="null" /> for what the host itself keeps.
	/// </param>
	/// <param name="section">
	///     The part of the partition that belongs to one invoked state machine; <see langword="null" /> for the partition
	///     itself, which has what the root keeps. Without a partition there are no sections.
	/// </param>
	/// <param name="key">The name of the storage in its partition or section.</param>
	/// <exception cref="StorageLockedException">
	///     The partition is of a tree that is in memory of another host. A storage that knows the address of
	///     that host tells it (<see cref="StorageLockedException.HostUri" />): the base address at which the host takes
	///     events.
	/// </exception>
	ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key);

	/// <summary>Removes one storage, addressed as in <see cref="GetTransactionalStorage" />.</summary>
	ValueTask RemoveTransactionalStorage(string? partition, string? section, string key);

	/// <summary>
	///     Removes all storages of the section; without a <paramref name="section" /> all of the partition, those of its
	///     sections too.
	/// </summary>
	ValueTask RemoveAllTransactionalStorage(string? partition, string? section);
}
