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

[TestClass]
public class StreamStorageReopenDefectTest
{
	[TestMethod]
	[DataRow(3)]
	[DataRow(4)]
	public async Task StorageOpenedAfterAnInterruptedShrinkIsReadableAgainAtTheNextStart(int failingWrite)
	{
		var stream = new FailingWriteStream();
		var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k", value: "v0");
		await storage.CheckPoint(level: 0);
		bucket.Add(key: "k", value: "v1");
		await storage.CheckPoint(level: 0);

		stream.FailWriteCountdown = failingWrite;

		await Assert.ThrowsExactlyAsync<IOException>(async () => await storage.Shrink());

		var afterFailure = stream.ToArray();

		var firstStart = new MemoryStream(afterFailure);

		await using (var first = CreateStorage(firstStart))
		{
			await first.InitializeAsync();
			Assert.AreEqual(expected: "v1", new Bucket(first).GetString("k"));
		}

		var secondStart = new MemoryStream(firstStart.ToArray());
		await using var second = CreateStorage(secondStart);
		await second.InitializeAsync();
		Assert.AreEqual(expected: "v1", new Bucket(second).GetString("k"));
	}

	[TestMethod]
	public async Task StorageThatIsCutAtTheStartSaysSoWithoutTheContent()
	{
		var stream = new MemoryStream();
		var first = CreateStorage(stream);
		await first.InitializeAsync();
		var bucket = new Bucket(first);
		bucket.Add(key: "secret-key", value: "secret-value");
		await first.CheckPoint(level: 0);
		bucket.Add(key: "secret-key", value: "secret-value-2");
		await first.CheckPoint(level: 1);
		await first.DisposeAsync();

		var recorder = new LogRecorder<StreamStorage>();
		await using var second = new StreamStorage(new MemoryStream(stream.ToArray()), disposeStream: true, rollbackLevel: 0)
								 {
									 InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
									 InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
									 Logger = recorder
								 };
		await second.InitializeAsync();

		var record = recorder.Records.Single();
		Assert.AreEqual(Level.Warning, record.Level);
		Assert.IsFalse(record.Message!.Contains(value: "secret", StringComparison.Ordinal), message: "The record names sizes, never keys or values.");
	}

	private static StreamStorage CreateStorage(Stream stream) =>
		new(stream, disposeStream: false)
		{
			InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
			InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
			Logger = Mock.Of<ILogger<StreamStorage>>()
		};

	private sealed class FailingWriteStream : MemoryStream
	{
		public int FailWriteCountdown { get; set; }

		public override Task WriteAsync(byte[] buffer,
										int offset,
										int count,
										CancellationToken cancellationToken)
		{
			if (--FailWriteCountdown == 0)
			{
				throw new IOException("The write failed.");
			}

			return base.WriteAsync(buffer, offset, count, cancellationToken);
		}
	}
}
