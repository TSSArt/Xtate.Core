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
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     The records of <see cref="FileStorageProvider" />: a storage that cannot be read names its file, the removal
///     of a partition is routine.
/// </summary>
[TestClass]
public class FileStorageProviderRecordsTest
{
	private const int StorageUnreadableEventId = 15201;

	private const int StorageRemovedEventId = 15202;

	private readonly List<Stream> _streams = [];

	private string _directory = null!;

	[TestInitialize]
	public void Initialize() => _directory = Path.Combine(Path.GetTempPath(), "xtate-file-storage-" + Guid.NewGuid().ToString("N"));

	[TestCleanup]
	public void Cleanup()
	{
		foreach (var stream in _streams)
		{
			stream.Dispose();
		}

		if (Directory.Exists(_directory))
		{
			Directory.Delete(_directory, recursive: true);
		}
	}

	[TestMethod]
	public async Task StorageThatCannotBeRead_IsLoggedAsAnErrorWithItsFileAndTheFileIsClosed()
	{
		var recorder = new LogRecorder<FileStorageProvider>();
		var provider = NewProvider(recorder, static _ => throw new PersistenceException("incorrect data format"));

		await Assert.ThrowsExactlyAsync<PersistenceException>(async () => await provider.GetTransactionalStorage(partition: "sm-damaged", section: null, key: "ctx"));

		var record = recorder.Records.Single();
		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(StorageUnreadableEventId, record.EventId);
		Assert.Contains(substring: "sm-damaged", record.Message!);
		Assert.Contains(substring: "ctx", record.Message!);
		Assert.Contains(_directory, record.Message!);
		Assert.IsInstanceOfType<PersistenceException>(record.Entity);

		// The file is closed: it can be deleted.
		File.Delete(Path.Combine(_directory, path2: "sm-damaged", path3: "ctx"));
	}

	[TestMethod]
	public async Task StorageThatIsLockedByAnotherHost_IsNotLoggedHere()
	{
		var recorder = new LogRecorder<FileStorageProvider>();
		var provider = NewProvider(recorder, Keep);

		await using var first = await provider.GetTransactionalStorage(partition: "sm-locked", section: null, key: "ctx");

		await Assert.ThrowsExactlyAsync<IOException>(async () => await provider.GetTransactionalStorage(partition: "sm-locked", section: null, key: "ctx"));

		Assert.IsEmpty(recorder.Records, message: "The IOException of a lock names the path; nobody needs a second record.");
	}

	[TestMethod]
	public async Task RemovalOfAPartition_IsLoggedAsDebugWithTheNumberOfFiles()
	{
		var recorder = new LogRecorder<FileStorageProvider>();
		var provider = NewProvider(recorder, Keep);
		await (await provider.GetTransactionalStorage(partition: "sm-removed", section: null, key: "ctx")).DisposeAsync();
		_streams[0].Dispose();

		await provider.RemoveAllTransactionalStorage(partition: "sm-removed", section: null);

		var record = recorder.Records.Single();
		Assert.AreEqual(Level.Debug, record.Level);
		Assert.AreEqual(StorageRemovedEventId, record.EventId);
		Assert.Contains(substring: "sm-removed", record.Message!);
		Assert.IsFalse(Directory.Exists(Path.Combine(_directory, path2: "sm-removed")));
	}

	private ValueTask<ITransactionalStorage> Keep(Stream stream)
	{
		_streams.Add(stream);

		return new ValueTask<ITransactionalStorage>(Mock.Of<ITransactionalStorage>());
	}

	private FileStorageProvider NewProvider(ILogger<FileStorageProvider> logger, Func<Stream, ValueTask<ITransactionalStorage>> factory) =>
		new()
		{
			Options = Mock.Of<IFileStorageOptions>(options => options.Directory == _directory),
			TransactionalStorageFactory = factory,
			IoBoundTask = Mock.Of<IIoBoundTask>(task => task.Factory == Task.Factory),
			Logger = logger
		};
}
