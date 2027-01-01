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

using System.IO;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.DevTests;

[TestClass]
public class StateMachinePersistenceTest
{
	[ExcludeFromCodeCoverage]
	public class TestStorage : IStorageProvider
	{
		private readonly Signal _removed = new();

		private readonly ConcurrentDictionary<string, ConcurrentDictionary<(string? Section, string Key), MemoryStream>> _storage = new();

		public ICollection<string> Partitions => _storage.Keys;

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			if (string.IsNullOrEmpty(key)) throw new ArgumentException(message: @"Value cannot be null or empty.", nameof(key));

			var partitionStorage = _storage.GetOrAdd(partition ?? "", _ => new ConcurrentDictionary<(string? Section, string Key), MemoryStream>());
			var memStream = partitionStorage.GetOrAdd((section, key), _ => new MemoryStream());

			//var newMemStream = memStream;
			/*var newMemStream = new MemoryStream();
			var buffer = memStream.ToArray();
			newMemStream.Write(buffer, 0, buffer.Length);
			newMemStream.Position = 0;*/

			var streamStorage = new StreamStorage(memStream, disposeStream: false)
								{
									InMemoryStorageFactory = b => new InMemoryStorage(b),
									InMemoryStorageBaselineFactory = memory => new InMemoryStorage(memory.Span),
									Logger = Mock.Of<ILogger<StreamStorage>>()
								};
			await streamStorage.InitializeAsync();

			return streamStorage;
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key)
		{
			if (string.IsNullOrEmpty(key)) throw new ArgumentException(message: @"Value cannot be null or empty.", nameof(key));

			var partitionStorage = _storage.GetOrAdd(partition ?? "", _ => new ConcurrentDictionary<(string? Section, string Key), MemoryStream>());
			partitionStorage.TryRemove((section, key), out _);

			return default;
		}

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section)
		{
			if (section is null)
			{
				_storage.TryRemove(partition ?? "", out _);
			}
			else if (_storage.TryGetValue(partition ?? "", out var partitionStorage))
			{
				foreach (var id in partitionStorage.Keys.Where(id => id.Section == section))
				{
					partitionStorage.TryRemove(id, out _);
				}
			}

			_removed.Raise();

			return default;
		}

	#endregion

		/// <summary>The invoked state machines that have storages in the partition of their tree.</summary>
		public string[] Sections(string partition) =>
			_storage.TryGetValue(partition, out var partitionStorage) ? [.. partitionStorage.Keys.Select(static id => id.Section).OfType<string>().Distinct()] : [];

		public bool ContainsPartition(string? partition) => _storage.ContainsKey(partition ?? "");

		/// <summary>Whether an invoked state machine has storages in the partition of its tree.</summary>
		public bool ContainsSection(string partition, string section) => Sections(partition).Contains(section);

		public Task WaitForRemoval(string partition) => _removed.WaitFor(() => !ContainsPartition(partition), () => $"the removal of {partition}");
	}
}
