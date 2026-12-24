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
using System.Threading;
using Xtate.Logging;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A <see cref="StreamStorage.CheckPoint" /> whose write fails: what the storage shows afterwards and what a later
///     start reads must stay the same data.
/// </summary>
[TestClass]
public class StreamStorageFailedCheckPointDefectTest
{
	[TestMethod]
	public async Task ChangesOfAFailedCheckPoint_AreWrittenByTheNextCheckPoint()
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k", value: "v");

		stream.FailNextWrite(bytesWrittenBeforeFailure: 0);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.CheckPoint(0));

		await storage.CheckPoint(0);

		Assert.AreEqual(expected: "v", bucket.GetString("k"), message: "The storage still shows the change.");
		Assert.AreEqual(expected: "v", await ReadAfterRestart(stream, key: "k"), message: "What the storage shows is what a later start reads.");
	}

	[TestMethod]
	public async Task ChangesOfAFailedCheckPoint_AreWrittenTogetherWithLaterChanges()
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k1", value: "v1");

		stream.FailNextWrite(bytesWrittenBeforeFailure: 0);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.CheckPoint(0));

		bucket.Add(key: "k2", value: "v2");
		await storage.CheckPoint(0);

		Assert.AreEqual(expected: "v1", bucket.GetString("k1"), message: "The storage still shows the change.");
		Assert.AreEqual(expected: "v2", await ReadAfterRestart(stream, key: "k2"));
		Assert.AreEqual(expected: "v1", await ReadAfterRestart(stream, key: "k1"), message: "What the storage shows is what a later start reads.");
	}

	[TestMethod]
	public async Task CheckPointAfterAPartlyWrittenCheckPoint_LeavesAStorageThatCanBeOpened()
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k0", value: "v0");
		await storage.CheckPoint(0);
		bucket.Add(key: "k1", value: "a-value-that-is-cut-in-the-middle");

		stream.FailNextWrite(bytesWrittenBeforeFailure: 5);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.CheckPoint(0));

		bucket.Add(key: "k2", value: "v2");
		await storage.CheckPoint(0);

		Assert.AreEqual(expected: "v0", await ReadAfterRestart(stream, key: "k0"));
		Assert.AreEqual(expected: "v2", await ReadAfterRestart(stream, key: "k2"));
	}

	[TestMethod]
	public async Task PartlyWrittenCheckPoint_LeavesTheCommittedDataReadable()
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k0", value: "v0");
		await storage.CheckPoint(0);
		bucket.Add(key: "k1", value: "a-value-that-is-cut-in-the-middle");

		stream.FailNextWrite(bytesWrittenBeforeFailure: 5);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.CheckPoint(0));

		Assert.AreEqual(expected: "v0", await ReadAfterRestart(stream, key: "k0"));
		Assert.IsNull(await ReadAfterRestart(stream, key: "k1"), message: "A record that was not written completely is not committed.");
	}

	[TestMethod]
	[DataRow(0, 3, DisplayName = "The copy at the end is cut")]
	[DataRow(0, 0, DisplayName = "The copy at the end is not written")]
	[DataRow(1, 0, DisplayName = "The skip block at the start is not written")]
	[DataRow(2, 0, DisplayName = "The data at the start is not written")]
	[DataRow(3, 0, DisplayName = "The first bytes at the start are not written")]
	public async Task CheckPointAfterAShrinkThatFailed_IsReadAfterARestart(int writesBeforeFailure, int bytesWrittenBeforeFailure)
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k0", value: "v0");
		await storage.CheckPoint(0);
		bucket.Add(key: "k0", value: "v1");
		await storage.CheckPoint(0);
		stream.FailNextWrite(bytesWrittenBeforeFailure, writesBeforeFailure);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.Shrink());

		bucket.Add(key: "k2", value: "v2");
		await storage.CheckPoint(0);

		Assert.AreEqual(expected: "v1", await ReadAfterRestart(stream, key: "k0"));
		Assert.AreEqual(expected: "v2", await ReadAfterRestart(stream, key: "k2"), message: "The check point made after the failed shrink is read.");
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(3)]
	public async Task ShrinkThatFailed_KeepsTheCheckPointThatCanBeRolledBack(int writesBeforeFailure)
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k", value: "a long value that is overwritten");
		await storage.CheckPoint(0);
		bucket.Add(key: "k", value: "v0");
		await storage.CheckPoint(0);
		bucket.Add(key: "k", value: "v1");
		await storage.CheckPoint(1);
		stream.FailNextWrite(bytesWrittenBeforeFailure: 0, writesBeforeFailure);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.Shrink());

		Assert.AreEqual(expected: "v1", await ReadAfterRestart(stream, key: "k"));
		Assert.AreEqual(expected: "v0", await ReadAfterRestart(stream, key: "k", rollbackLevel: 0));
	}

	[TestMethod]
	public async Task CutOfAPartlyWrittenCheckPoint_IsRecorded()
	{
		var stream = new FailingWriteStream();
		var recorder = new LogRecorder<StreamStorage>();
		var storage = new StreamStorage(stream, disposeStream: false)
					  {
						  InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
						  InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
						  Logger = recorder
					  };
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k0", value: "v0");
		await storage.CheckPoint(0);
		var committedLength = stream.Length;
		bucket.Add(key: "k1", value: "a-value-that-is-cut-in-the-middle");
		stream.FailNextWrite(bytesWrittenBeforeFailure: 5);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.CheckPoint(0));

		await storage.CheckPoint(0);

		Assert.HasCount(expected: 1, recorder.Records);
		var record = recorder.Records[0];
		Assert.AreEqual(Level.Info, record.Level);
		Assert.AreEqual(expected: 15212, record.EventId);
		Assert.Contains($"BytesBefore: [{committedLength + 5}], BytesAfter: [{committedLength}]", record.Message!);
	}

	private static async Task<string?> ReadAfterRestart(MemoryStream stream, string key, int? rollbackLevel = null)
	{
		await using var storage = CreateStorage(new MemoryStream(stream.ToArray()), rollbackLevel);
		await storage.InitializeAsync();

		return new Bucket(storage).GetString(key);
	}

	private static StreamStorage CreateStorage(Stream stream, int? rollbackLevel = null) =>
		new(stream, disposeStream: false, rollbackLevel)
		{
			InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
			InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
			Logger = Mock.Of<ILogger<StreamStorage>>()
		};

	/// <summary>A stream whose next write stores only the first bytes and fails.</summary>
	private sealed class FailingWriteStream : MemoryStream
	{
		private int? _bytesWrittenBeforeFailure;

		private int _writesBeforeFailure;

		/// <summary>The write after <paramref name="writesBeforeFailure" /> more writes stores only the first bytes and fails.</summary>
		public void FailNextWrite(int bytesWrittenBeforeFailure, int writesBeforeFailure = 0)
		{
			_bytesWrittenBeforeFailure = bytesWrittenBeforeFailure;
			_writesBeforeFailure = writesBeforeFailure;
		}

		public override async Task WriteAsync(byte[] buffer,
											  int offset,
											  int count,
											  CancellationToken cancellationToken)
		{
			if (_bytesWrittenBeforeFailure is { } written && _writesBeforeFailure-- == 0)
			{
				_bytesWrittenBeforeFailure = null;

				await base.WriteAsync(buffer, offset, Math.Min(written, count), cancellationToken);

				throw new IOException("The write failed.");
			}

			await base.WriteAsync(buffer, offset, count, cancellationToken);
		}

	}
}
