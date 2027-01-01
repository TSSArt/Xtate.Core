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
///     What both storage providers promise for a partition and a key: the storage is found again under the same names
///     only, and the removal of a partition removes every storage of it and nothing of another partition.
/// </summary>
[TestClass]
public class StorageProviderPartitionTest
{
	private const string FileKind = "file";

	private const string MemoryKind = "memory";

	private string _directory = null!;

	[TestInitialize]
	public void Initialize() => _directory = Path.Combine(Path.GetTempPath(), "xtate-storage-provider-" + Guid.NewGuid().ToString("N"));

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(_directory))
		{
			Directory.Delete(_directory, recursive: true);
		}
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task Storage_IsFoundAgainUnderItsPartitionAndKey(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "one-ctx");

		Assert.AreEqual(expected: "one-ctx", await Read(provider, partition: "sm-one", key: "ctx"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task Storage_IsNotSharedWithAnotherKeyOrAnotherPartition(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "one-ctx");
		await Write(provider, partition: "sm-one", key: "evt", value: "one-evt");
		await Write(provider, partition: "sm-two", key: "ctx", value: "two-ctx");
		await Write(provider, partition: "host", key: "ctx", value: "host-ctx");

		Assert.AreEqual(expected: "one-ctx", await Read(provider, partition: "sm-one", key: "ctx"));
		Assert.AreEqual(expected: "one-evt", await Read(provider, partition: "sm-one", key: "evt"));
		Assert.AreEqual(expected: "two-ctx", await Read(provider, partition: "sm-two", key: "ctx"));
		Assert.AreEqual(expected: "host-ctx", await Read(provider, partition: "host", key: "ctx"));
		Assert.IsNull(await Read(provider, partition: "sm-two", key: "evt"));
		Assert.IsNull(await Read(provider, partition: "sm-three", key: "ctx"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task PartitionWithCharactersNoFileNameHas_IsAStorageOfItsOwn(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-a/b:c*d?e", key: "c<t>x|", value: "odd");
		await Write(provider, partition: "sm-a", key: "c", value: "plain");

		Assert.AreEqual(expected: "odd", await Read(provider, partition: "sm-a/b:c*d?e", key: "c<t>x|"));
		Assert.AreEqual(expected: "plain", await Read(provider, partition: "sm-a", key: "c"));
		Assert.IsNull(await Read(provider, partition: "sm-a/b:c*d?e", key: "c"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task RemovalOfAPartition_RemovesEveryStorageOfItAndNothingOfAnother(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "one-ctx");
		await Write(provider, partition: "sm-one", key: "evt", value: "one-evt");
		await Write(provider, partition: "sm-one", key: "sec", value: "one-sec");
		await Write(provider, partition: "sm-two", key: "ctx", value: "two-ctx");
		await Write(provider, partition: "host", key: "ctx", value: "host-ctx");

		await provider.RemoveAllTransactionalStorage(partition: "sm-one", section: null);

		Assert.IsNull(await Read(provider, partition: "sm-one", key: "ctx"));
		Assert.IsNull(await Read(provider, partition: "sm-one", key: "evt"));
		Assert.IsNull(await Read(provider, partition: "sm-one", key: "sec"));
		Assert.AreEqual(expected: "two-ctx", await Read(provider, partition: "sm-two", key: "ctx"));
		Assert.AreEqual(expected: "host-ctx", await Read(provider, partition: "host", key: "ctx"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task RemovalOfAPartitionThatHasNoStorage_ChangesNothing(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-two", key: "ctx", value: "two-ctx");

		await provider.RemoveAllTransactionalStorage(partition: "sm-one", section: null);

		Assert.AreEqual(expected: "two-ctx", await Read(provider, partition: "sm-two", key: "ctx"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task RemovedPartition_CanBeWrittenAnew(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "old");
		await provider.RemoveAllTransactionalStorage(partition: "sm-one", section: null);
		await Write(provider, partition: "sm-one", key: "evt", value: "new");

		Assert.IsNull(await Read(provider, partition: "sm-one", key: "ctx"));
		Assert.AreEqual(expected: "new", await Read(provider, partition: "sm-one", key: "evt"));
	}

	[TestMethod]
	[DataRow(FileKind, "sm-one")]
	[DataRow(MemoryKind, "sm-one")]
	[DataRow(FileKind, null)]
	[DataRow(MemoryKind, null)]
	public async Task RemovalOfOneStorage_KeepsTheOthersOfItsPartition(string kind, string? partition)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition, key: "ctx", value: "ctx-value");
		await Write(provider, partition, key: "evt", value: "evt-value");

		await provider.RemoveTransactionalStorage(partition, section: null, key: "ctx");

		Assert.IsNull(await Read(provider, partition, key: "ctx"));
		Assert.AreEqual(expected: "evt-value", await Read(provider, partition, key: "evt"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task StorageWithoutAPartition_IsRemovedApartFromThePartitions(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: null, key: "ctx", value: "none-ctx");
		await Write(provider, partition: "sm-one", key: "ctx", value: "one-ctx");

		Assert.AreEqual(expected: "none-ctx", await Read(provider, partition: null, key: "ctx"));

		await provider.RemoveAllTransactionalStorage(partition: null, section: null);

		Assert.IsNull(await Read(provider, partition: null, key: "ctx"));
		Assert.AreEqual(expected: "one-ctx", await Read(provider, partition: "sm-one", key: "ctx"));
	}

	/// <summary>A storage of the partition itself is no storage of a section, and a section may have the name of a key.</summary>
	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task Section_HasStoragesOfItsOwn(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "root");
		await Write(provider, partition: "sm-one", key: "ctx", value: "child", section: "child");
		await Write(provider, partition: "sm-one", key: "ctx", value: "named-as-key", section: "ctx");
		await Write(provider, partition: "sm-one", key: "ctx", value: "odd", section: "a/b:c*d?+");

		Assert.AreEqual(expected: "root", await Read(provider, partition: "sm-one", key: "ctx"));
		Assert.AreEqual(expected: "child", await Read(provider, partition: "sm-one", key: "ctx", section: "child"));
		Assert.AreEqual(expected: "named-as-key", await Read(provider, partition: "sm-one", key: "ctx", section: "ctx"));
		Assert.AreEqual(expected: "odd", await Read(provider, partition: "sm-one", key: "ctx", section: "a/b:c*d?+"));
		Assert.IsNull(await Read(provider, partition: "sm-one", key: "ctx", section: "other"));
		Assert.IsNull(await Read(provider, partition: "sm-two", key: "ctx", section: "child"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task RemovalOfASection_KeepsThePartitionAndItsOtherSections(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "root");
		await Write(provider, partition: "sm-one", key: "ctx", value: "child-ctx", section: "child");
		await Write(provider, partition: "sm-one", key: "evt", value: "child-evt", section: "child");
		await Write(provider, partition: "sm-one", key: "ctx", value: "other", section: "other");

		await provider.RemoveAllTransactionalStorage(partition: "sm-one", section: "child");

		Assert.AreEqual(expected: "root", await Read(provider, partition: "sm-one", key: "ctx"));
		Assert.AreEqual(expected: "other", await Read(provider, partition: "sm-one", key: "ctx", section: "other"));
		Assert.IsNull(await Read(provider, partition: "sm-one", key: "ctx", section: "child"));
		Assert.IsNull(await Read(provider, partition: "sm-one", key: "evt", section: "child"));
	}

	[TestMethod]
	[DataRow(FileKind)]
	[DataRow(MemoryKind)]
	public async Task RemovalOfAPartition_RemovesItsSections(string kind)
	{
		var provider = NewProvider(kind);

		await Write(provider, partition: "sm-one", key: "ctx", value: "root");
		await Write(provider, partition: "sm-one", key: "ctx", value: "child", section: "child");
		await Write(provider, partition: "sm-two", key: "ctx", value: "two-child", section: "child");

		await provider.RemoveAllTransactionalStorage(partition: "sm-one", section: null);

		Assert.IsNull(await Read(provider, partition: "sm-one", key: "ctx"));
		Assert.IsNull(await Read(provider, partition: "sm-one", key: "ctx", section: "child"));
		Assert.AreEqual(expected: "two-child", await Read(provider, partition: "sm-two", key: "ctx", section: "child"));
	}

	private static async Task Write(IStorageProvider provider,
									string? partition,
									string key,
									string value,
									string? section = null)
	{
		await using var storage = await provider.GetTransactionalStorage(partition, section, key);

		new Bucket(storage).Add(key: "value", value);
		await storage.CheckPoint(0);
	}

	private static async Task<string?> Read(IStorageProvider provider,
											string? partition,
											string key,
											string? section = null)
	{
		await using var storage = await provider.GetTransactionalStorage(partition, section, key);

		return new Bucket(storage).GetString("value");
	}

	private IStorageProvider NewProvider(string kind) =>
		kind == FileKind
			? new FileStorageProvider
			  {
				  Options = Mock.Of<IFileStorageOptions>(options => options.Directory == _directory),
				  TransactionalStorageFactory = Open,
				  IoBoundTask = Mock.Of<IIoBoundTask>(task => task.Factory == Task.Factory),
				  Logger = Mock.Of<ILogger<FileStorageProvider>>()
			  }
			: new InMemoryStorageProvider { SharedMemoryStreams = new SharedMemoryStreams<(string? Partition, string? Section, string Key)>(), TransactionalStorageFactory = Open };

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
