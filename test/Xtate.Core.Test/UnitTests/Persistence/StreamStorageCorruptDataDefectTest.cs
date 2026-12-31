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
///     Data that is not a storage: <see cref="StreamStorage" /> says so with a <see cref="PersistenceException" />, and
///     <see cref="FileStorageProvider" /> names the file in its record.
/// </summary>
[TestClass]
public class StreamStorageCorruptDataDefectTest
{
	private const int StorageUnreadableEventId = 15201;

	[TestMethod]
	public async Task MarkThatIsNotAnEncodedNumber_IsReportedAsPersistenceException()
	{
		await using var storage = CreateStorage(new MemoryStream([0x80]));

		await AssertPersistenceException(storage);
	}

	[TestMethod]
	public async Task SizeThatIsNotAnEncodedNumber_IsReportedAsPersistenceException()
	{
		await using var storage = CreateStorage(new MemoryStream([0x01, 0xFF]));

		await AssertPersistenceException(storage);
	}

	[TestMethod]
	public async Task RecordWithoutTheLengthOfItsValue_IsReportedAsPersistenceException()
	{
		await using var storage = CreateStorage(new MemoryStream([0x01, 0x02, 0x01, 0x80]));

		await AssertPersistenceException(storage);
	}

	[TestMethod]
	public async Task KeyLengthThatIsNotAnEncodedNumber_IsReportedAsPersistenceException()
	{
		await using var storage = CreateStorage(new MemoryStream([0x01, 0x02, 0x80, 0x00]));

		await AssertPersistenceException(storage);
	}

	[TestMethod]
	public async Task RecordWithAnUnknownMark_IsReportedAsPersistenceException()
	{
		// 0x03 is a check point of level 1; an even mark other than 0, 2 and 4 is no record.
		await using var storage = CreateStorage(new MemoryStream([0x06, 0x00]));

		await AssertPersistenceException(storage);
	}

	[TestMethod]
	[DataRow(new byte[] { 0x80 }, DisplayName = "Mark that is not an encoded number")]
	[DataRow(new byte[] { 0x01, 0x02, 0x01, 0x80 }, DisplayName = "Record without the length of its value")]
	public async Task FileThatIsNotAStorage_IsLoggedWithItsFile(byte[] content)
	{
		var directory = Path.Combine(Path.GetTempPath(), "xtate-corrupt-storage-" + Guid.NewGuid().ToString("N"));

		try
		{
			Directory.CreateDirectory(Path.Combine(directory, path2: "sm-damaged"));
			File.WriteAllBytes(Path.Combine(directory, path2: "sm-damaged", path3: "ctx"), content);

			var recorder = new LogRecorder<FileStorageProvider>();
			var provider = new FileStorageProvider
						   {
							   Options = Mock.Of<IFileStorageOptions>(options => options.Directory == directory),
							   TransactionalStorageFactory = Open,
							   IoBoundTask = Mock.Of<IIoBoundTask>(task => task.Factory == Task.Factory),
							   Logger = recorder
						   };

			try
			{
				await (await provider.GetTransactionalStorage(partition: "sm-damaged", section: null, key: "ctx")).DisposeAsync();

				Assert.Fail("A file that is not a storage is not opened.");
			}
			catch (Exception ex) when (ex is not AssertFailedException)
			{
				// The type of the exception is the subject of the other tests.
			}

			Assert.HasCount(expected: 1, recorder.Records, message: "The record that names the unreadable file.");
			var record = recorder.Records[0];
			Assert.AreEqual(Level.Error, record.Level);
			Assert.AreEqual(StorageUnreadableEventId, record.EventId);
			Assert.Contains(Path.Combine(directory, path2: "sm-damaged", path3: "ctx"), record.Message!);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	private static async Task AssertPersistenceException(StreamStorage storage)
	{
		try
		{
			await storage.InitializeAsync();
		}
		catch (PersistenceException)
		{
			return;
		}
		catch (Exception ex)
		{
			Assert.Fail($"Data that is not a storage is reported as {ex.GetType().Name}, not as PersistenceException.");
		}

		Assert.Fail("Data that is not a storage is not opened.");
	}

	private static async ValueTask<ITransactionalStorage> Open(Stream stream)
	{
		var storage = CreateStorage(stream);

		await storage.InitializeAsync();

		return storage;
	}

	private static StreamStorage CreateStorage(Stream stream) =>
		new(stream)
		{
			InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
			InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
			Logger = Mock.Of<ILogger<StreamStorage>>()
		};
}
