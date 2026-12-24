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
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A <see cref="RecordLog" /> whose storage fails to write: the log that goes on, and the log a later start reads,
///     hold the same records.
/// </summary>
[TestClass]
public class RecordLogFailedCommitDefectTest
{
	private const int ValueKey = 1;

	[TestMethod]
	public async Task CommitAfterAPartlyWrittenCommit_LeavesExactlyTheCommittedRecords()
	{
		var stream = new FailingWriteStream();
		var storage = await Open(stream);
		var log = new RecordLog(storage);
		log.Append(type: 1).Add(ValueKey, value: 10);
		await log.Commit();

		log.Append(type: 1).Add(ValueKey, value: 11);
		stream.FailNextWrite(bytesWrittenBeforeFailure: 3);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await log.Commit());

		Assert.AreEqual(expected: 1, log.Count, message: "The record of the failed commit was not appended.");

		log.Append(type: 1).Add(ValueKey, value: 12);
		await log.Commit();

		CollectionAssert.AreEqual(new[] { (0, 1, 10), (1, 1, 12) }, await ReadAfterRestart(stream));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task CommitAfterAFailedCompact_LeavesTheRecordsTheLogShows(bool failNextCommit)
	{
		var stream = new FailingWriteStream();
		var storage = await Open(stream);
		var log = new RecordLog(storage);
		log.Append(type: 1).Add(ValueKey, value: 10);
		log.Append(type: 1).Add(ValueKey, value: 11);
		log.Append(type: 1).Add(ValueKey, value: 12);
		await log.Commit();

		stream.FailNextWrite(bytesWrittenBeforeFailure: 0);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await log.Compact(currentRecords: 1, () => log.Append(type: 2).Add(ValueKey, value: 20)));

		var number = log.Count;

		if (failNextCommit)
		{
			log.Append(type: 4).Add(ValueKey, value: 40);
			stream.FailNextWrite(bytesWrittenBeforeFailure: 3);
			await Assert.ThrowsExactlyAsync<IOException>(async () => await log.Commit());
			Assert.AreEqual(number, log.Count);
		}

		log.Append(type: 3).Add(ValueKey, value: 30);
		await log.Commit();

		var records = string.Join(separator: ", ", await ReadAfterRestart(stream));

		// Either the compaction did not happen and the record follows the old ones, or it did and the record follows the new one.
		if (number == 3)
		{
			Assert.AreEqual(expected: "(0, 1, 10), (1, 1, 11), (2, 1, 12), (3, 3, 30)", records);
		}
		else
		{
			Assert.AreEqual(expected: "(0, 2, 20), (1, 3, 30)", records);
		}
	}

	[TestMethod]
	public async Task PartlyWrittenCompact_LeavesALogThatCanBeRead()
	{
		var stream = new FailingWriteStream();
		var storage = await Open(stream);
		var log = new RecordLog(storage);
		log.Append(type: 1).Add(ValueKey, value: 10);
		log.Append(type: 1).Add(ValueKey, value: 11);
		log.Append(type: 1).Add(ValueKey, value: 12);
		await log.Commit();

		stream.FailNextWrite(bytesWrittenBeforeFailure: 3);
		await Assert.ThrowsExactlyAsync<IOException>(async () => await log.Compact(currentRecords: 1, () => log.Append(type: 2).Add(ValueKey, value: 20)));

		CollectionAssert.AreEqual(new[] { (0, 1, 10), (1, 1, 11), (2, 1, 12) }, await ReadAfterRestart(stream));
	}

	private static async Task<List<(int Number, int Type, int Value)>> ReadAfterRestart(MemoryStream stream)
	{
		await using var storage = await Open(new MemoryStream(stream.ToArray()));

		return [.. from entry in new RecordLog(storage).Read() select (entry.Number, entry.Type, entry.Record.GetInt32(ValueKey))];
	}

	private static async Task<StreamStorage> Open(Stream stream)
	{
		var storage = new StreamStorage(stream, disposeStream: false)
					  {
						  InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
						  InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
						  Logger = Mock.Of<ILogger<StreamStorage>>()
					  };

		await storage.InitializeAsync();

		return storage;
	}

	/// <summary>A stream whose next write stores only the first bytes and fails.</summary>
	private sealed class FailingWriteStream : MemoryStream
	{
		private int? _bytesWrittenBeforeFailure;

		public void FailNextWrite(int bytesWrittenBeforeFailure) => _bytesWrittenBeforeFailure = bytesWrittenBeforeFailure;

		public override async Task WriteAsync(byte[] buffer,
											  int offset,
											  int count,
											  CancellationToken cancellationToken)
		{
			if (_bytesWrittenBeforeFailure is { } written)
			{
				_bytesWrittenBeforeFailure = null;

				await base.WriteAsync(buffer, offset, Math.Min(written, count), cancellationToken);

				throw new IOException("The write failed.");
			}

			await base.WriteAsync(buffer, offset, count, cancellationToken);
		}
	}
}
