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

using System.IO;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class InMemoryStorageProvider : IStorageProvider
{
	public required SharedMemoryStreams<(string? Partition, string? Section, string Key)> SharedMemoryStreams { private get; [SetByIoC] set; }

	public required Func<Stream, ValueTask<ITransactionalStorage>> TransactionalStorageFactory { private get; [SetByIoC] init; }

#region Interface IStorageProvider

	public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
	{
		var stream = SharedMemoryStreams.OpenWrite((partition, section, key));

		return await TransactionalStorageFactory(stream).ConfigureAwait(false);
	}

	public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key)
	{
		SharedMemoryStreams.Delete((partition, section, key));

		return default;
	}

	public ValueTask RemoveAllTransactionalStorage(string? partition, string? section)
	{
		SharedMemoryStreams.DeleteAll(tuple => tuple.Partition == partition && (section is null || tuple.Section == section));

		return default;
	}

#endregion
}
