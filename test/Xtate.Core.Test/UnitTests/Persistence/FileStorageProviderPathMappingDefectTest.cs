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
using Xtate.IoBoundTask;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     How <see cref="FileStorageProvider" /> maps partitions and keys to the file system: two partitions never share
///     data, and no name leaves the directory of the provider. A name the file system cannot keep apart may be refused.
/// </summary>
[TestClass]
public class FileStorageProviderPathMappingDefectTest
{
	private string _directory = null!;

	private string _outer = null!;

	[TestInitialize]
	public void Initialize()
	{
		// The directory of the provider is nested: a name that leaves it stays inside the folder of the test.
		_outer = Path.Combine(Path.GetTempPath(), "xtate-file-mapping-" + Guid.NewGuid().ToString("N"));
		_directory = Path.Combine(_outer, path2: "storage");
		Directory.CreateDirectory(_directory);
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(_outer))
		{
			Directory.Delete(_outer, recursive: true);
		}
	}

	[TestMethod]
	[DataRow("sm-ABC", DisplayName = "Partitions that differ by case")]
	[DataRow("sm-abc.", DisplayName = "Partitions that differ by a trailing dot")]
	public async Task PartitionsThatDifferOnlyForTheFileSystem_DoNotShareData(string otherPartition)
	{
		var provider = NewProvider();

		await using (var storage = await provider.GetTransactionalStorage(partition: "sm-abc", key: "ctx"))
		{
			new Bucket(storage).Add(key: "k", value: "secret");
			await storage.CheckPoint(0);
		}

		Assert.IsNull(await ReadOrRefused(provider, otherPartition, key: "ctx"), message: "Another partition never reads the data of this one.");
	}

	[TestMethod]
	[DataRow("CTX", DisplayName = "Keys that differ by case")]
	[DataRow("ctx.", DisplayName = "Keys that differ by a trailing dot")]
	public async Task KeysThatDifferOnlyForTheFileSystem_DoNotShareData(string otherKey)
	{
		var provider = NewProvider();

		await using (var storage = await provider.GetTransactionalStorage(partition: "sm-abc", key: "ctx"))
		{
			new Bucket(storage).Add(key: "k", value: "secret");
			await storage.CheckPoint(0);
		}

		Assert.IsNull(await ReadOrRefused(provider, partition: "sm-abc", otherKey), message: "Another key never reads the data of this one.");
	}

	[TestMethod]
	[DataRow("sm-ABC", DisplayName = "Partitions that differ by case")]
	[DataRow("sm-abc.", DisplayName = "Partitions that differ by a trailing dot")]
	public async Task RemovalOfAPartition_KeepsThePartitionThatDiffersOnlyForTheFileSystem(string otherPartition)
	{
		var provider = NewProvider();

		await using (var storage = await provider.GetTransactionalStorage(partition: "sm-abc", key: "ctx"))
		{
			new Bucket(storage).Add(key: "k", value: "kept");
			await storage.CheckPoint(0);
		}

		try
		{
			await provider.RemoveAllTransactionalStorage(otherPartition);
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			// The name is refused: nothing is removed.
		}

		Assert.AreEqual(expected: "kept", await ReadOrRefused(provider, partition: "sm-abc", key: "ctx"));
	}

	[TestMethod]
	public async Task PartitionOfTwoDots_DoesNotLeaveTheDirectoryOfTheProvider()
	{
		var provider = NewProvider();

		try
		{
			await using var storage = await provider.GetTransactionalStorage(partition: "..", key: "ctx");

			new Bucket(storage).Add(key: "k", value: "v");
			await storage.CheckPoint(0);
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			// The name is refused.
		}

		Assert.IsFalse(File.Exists(Path.Combine(_outer, path2: "ctx")), message: "No file is created outside the directory of the provider.");
	}

	[TestMethod]
	public async Task RemovalOfThePartitionOfTwoDots_DeletesNothingOutsideTheDirectoryOfTheProvider()
	{
		var provider = NewProvider();
		var neighbour = Path.Combine(_outer, path2: "neighbour.txt");
		File.WriteAllText(neighbour, contents: "not a storage");

		try
		{
			await provider.RemoveAllTransactionalStorage("..");
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			// The name is refused.
		}

		Assert.IsTrue(File.Exists(neighbour), message: "A file outside the directory of the provider is not deleted.");
	}

	[TestMethod]
	public async Task RemovalOfThePartitionOfOneDot_KeepsTheOtherPartitions()
	{
		var provider = NewProvider();

		await using (var storage = await provider.GetTransactionalStorage(partition: "sm-abc", key: "ctx"))
		{
			new Bucket(storage).Add(key: "k", value: "kept");
			await storage.CheckPoint(0);
		}

		try
		{
			await provider.RemoveAllTransactionalStorage(".");
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			// The name is refused.
		}

		Assert.AreEqual(expected: "kept", await ReadOrRefused(provider, partition: "sm-abc", key: "ctx"));
	}

	[TestMethod]
	public async Task KeyOfTwoDots_IsAStorageOrIsRefusedByName()
	{
		var provider = NewProvider();

		try
		{
			await using var storage = await provider.GetTransactionalStorage(partition: "sm-abc", key: "..");

			new Bucket(storage).Add(key: "k", value: "v");
			await storage.CheckPoint(0);
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			return;
		}

		Assert.AreEqual(expected: "v", await ReadOrRefused(provider, partition: "sm-abc", key: ".."));
	}

	[TestMethod]
	[DataRow("con", "ctx", DisplayName = "Partition 'con'")]
	[DataRow("sm-abc", "nul", DisplayName = "Key 'nul'")]
	[DataRow("sm-abc", "com1", DisplayName = "Key 'com1'")]
	[DataRow("lpt9", "ctx", DisplayName = "Partition 'lpt9'")]
	public async Task NameOfADeviceOfWindows_IsAStorageOfItsOwn(string partition, string key)
	{
		var provider = NewProvider();

		await using (var storage = await provider.GetTransactionalStorage(partition, key))
		{
			new Bucket(storage).Add(key: "k", value: "v");
			await storage.CheckPoint(0);
		}

		Assert.AreEqual(expected: "v", await ReadOrRefused(provider, partition, key));
	}

	[TestMethod]
	[DataRow("", "ctx", DisplayName = "Empty partition")]
	[DataRow("sm-abc", "", DisplayName = "Empty key")]
	public async Task EmptyName_IsRefused(string partition, string key)
	{
		var provider = NewProvider();

		await Assert.ThrowsAsync<ArgumentException>(async () => await provider.GetTransactionalStorage(partition, key));
	}

	[TestMethod]
	public async Task RemovalOfTheEmptyPartition_KeepsTheOtherPartitions()
	{
		var provider = NewProvider();

		await using (var storage = await provider.GetTransactionalStorage(partition: "sm-abc", key: "ctx"))
		{
			new Bucket(storage).Add(key: "k", value: "kept");
			await storage.CheckPoint(0);
		}

		try
		{
			await provider.RemoveAllTransactionalStorage("");
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			// The name is refused.
		}

		Assert.AreEqual(expected: "kept", await ReadOrRefused(provider, partition: "sm-abc", key: "ctx"));
	}

	/// <summary>The value of the storage; <see langword="null" /> when there is none or when the name is refused.</summary>
	private static async Task<string?> ReadOrRefused(FileStorageProvider provider, string partition, string key)
	{
		try
		{
			await using var storage = await provider.GetTransactionalStorage(partition, key);

			return new Bucket(storage).GetString("k");
		}
		catch (Exception ex) when (ex is ArgumentException or PersistenceException)
		{
			return null;
		}
	}

	private FileStorageProvider NewProvider() =>
		new()
		{
			Options = Mock.Of<IFileStorageOptions>(options => options.Directory == _directory),
			TransactionalStorageFactory = Open,
			IoBoundTask = Mock.Of<IIoBoundTask>(task => task.Factory == Task.Factory),
			Logger = Mock.Of<ILogger<FileStorageProvider>>()
		};

	private static async ValueTask<ITransactionalStorage> Open(Stream stream)
	{
		var storage = new StreamStorage(stream)
					  {
						  InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
						  InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
						  Logger = Mock.Of<ILogger<StreamStorage>>()
					  };

		await storage.InitializeAsync();

		return storage;
	}
}
