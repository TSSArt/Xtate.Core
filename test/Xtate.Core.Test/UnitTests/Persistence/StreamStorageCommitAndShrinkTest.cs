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
///     What <see cref="StreamStorage" /> promises to the code that only commits (level 0) and shrinks: a commit is read at
///     the next start, what was not committed is not, and a shrink keeps exactly the current data in a smaller stream.
/// </summary>
[TestClass]
public class StreamStorageCommitAndShrinkTest
{
	[TestMethod]
	public async Task CommittedChanges_AreReadAtTheNextStart()
	{
		var stream = new MemoryStream();

		await using (var storage = await Open(stream))
		{
			var bucket = new Bucket(storage);
			bucket.Add(key: "a", value: "1");
			bucket.Add(key: "b", value: "2");
			await storage.CheckPoint(0);
			bucket.Add(key: "b", value: "3");
			bucket.Remove("a");
			bucket.Add(key: "c", value: "4");
			await storage.CheckPoint(0);
		}

		CollectionAssert.AreEqual(new[] { null, "3", "4" }, await ReadAtTheNextStart(stream, "a", "b", "c"));
	}

	[TestMethod]
	public async Task ChangesThatAreNotCommitted_AreNotReadAtTheNextStart()
	{
		var stream = new MemoryStream();

		await using (var storage = await Open(stream))
		{
			var bucket = new Bucket(storage);
			bucket.Add(key: "a", value: "1");
			await storage.CheckPoint(0);
			bucket.Add(key: "a", value: "2");
			bucket.Add(key: "b", value: "3");

			Assert.AreEqual(expected: "2", bucket.GetString("a"), message: "The storage itself shows the change at once.");
		}

		CollectionAssert.AreEqual(new[] { "1", null }, await ReadAtTheNextStart(stream, "a", "b"));
	}

	[TestMethod]
	public async Task CommitWithoutChanges_WritesNothing()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		new Bucket(storage).Add(key: "a", value: "1");
		await storage.CheckPoint(0);
		var length = stream.Length;

		await storage.CheckPoint(0);

		Assert.AreEqual(expected: 8L, length);
		Assert.AreEqual(expected: 8L, stream.Length);
	}

	[TestMethod]
	public async Task RemovedSubtree_IsGoneAtTheNextStart()
	{
		var stream = new MemoryStream();

		await using (var storage = await Open(stream))
		{
			var bucket = new Bucket(storage);
			bucket.Nested("x").Add(key: 1, value: "x1");
			bucket.Nested("x").Add(key: 2, value: "x2");
			bucket.Nested("y").Add(key: 1, value: "y1");
			await storage.CheckPoint(0);
			bucket.RemoveSubtree("x");
			await storage.CheckPoint(0);
		}

		await using var next = await Open(new MemoryStream(stream.ToArray()));
		var nextBucket = new Bucket(next);

		Assert.IsNull(nextBucket.Nested("x").GetString(1));
		Assert.IsNull(nextBucket.Nested("x").GetString(2));
		Assert.AreEqual(expected: "y1", nextBucket.Nested("y").GetString(1));
	}

	[TestMethod]
	public async Task Shrink_KeepsExactlyTheCurrentDataInASmallerStream()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		var bucket = new Bucket(storage);

		for (var i = 0; i < 10; i++)
		{
			bucket.Add(key: "a", "value-" + i);
			await storage.CheckPoint(0);
		}

		bucket.Add(key: "b", value: "other");
		await storage.CheckPoint(0);

		Assert.AreEqual(expected: 152L, stream.Length, message: "Ten commits of 12 bytes and one of 10, each with a mark and a size.");

		await storage.Shrink();

		Assert.AreEqual(expected: 24L, stream.Length, message: "One record: mark, size, the entry of a (12 bytes) and the entry of b (10 bytes).");
		CollectionAssert.AreEqual(new[] { "value-9", "other" }, await ReadAtTheNextStart(stream, "a", "b"));
		Assert.AreEqual(expected: "value-9", bucket.GetString("a"), message: "The storage that was shrunk still shows the data.");
		Assert.AreEqual(expected: "other", bucket.GetString("b"));
	}

	[TestMethod]
	public async Task Shrink_LeavesAStreamWithLessGarbageThanData()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		var bucket = new Bucket(storage);

		bucket.Add(key: "a", value: "value-0");
		bucket.Add(key: "b", value: "a longer value that is not overwritten");
		await storage.CheckPoint(0);
		bucket.Add(key: "a", value: "value-1");
		await storage.CheckPoint(0);

		var length = stream.Length;

		await storage.Shrink();

		Assert.AreEqual(length, stream.Length, message: "The old value of a (12 bytes) is less than the data (12 and 43 bytes): the stream is not rewritten.");
		CollectionAssert.AreEqual(new[] { "value-1", "a longer value that is not overwritten" }, await ReadAtTheNextStart(stream, "a", "b"));
	}

	[TestMethod]
	public async Task ShrinkAfterRemovals_DropsTheRemovedDataFromTheStream()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		var bucket = new Bucket(storage);
		bucket.Add(key: "a", value: "removed-value");
		bucket.Add(key: "b", value: "kept");
		bucket.Nested("sub").Add(key: 1, value: "removed-subtree");
		await storage.CheckPoint(0);
		bucket.Remove("a");
		bucket.RemoveSubtree("sub");
		await storage.CheckPoint(0);

		await storage.Shrink();

		Assert.AreEqual(expected: 11L, stream.Length, message: "One record: mark, size, the entry of b (9 bytes).");

		await using var next = await Open(new MemoryStream(stream.ToArray()));
		var nextBucket = new Bucket(next);
		Assert.IsNull(nextBucket.GetString("a"));
		Assert.AreEqual(expected: "kept", nextBucket.GetString("b"));
		Assert.IsNull(nextBucket.Nested("sub").GetString(1));
	}

	[TestMethod]
	public async Task ShrinkOfAStorageWhereEverythingIsRemoved_LeavesAnEmptyStream()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		var bucket = new Bucket(storage);
		bucket.Add(key: "a", value: "1");
		await storage.CheckPoint(0);
		bucket.Remove("a");
		await storage.CheckPoint(0);

		await storage.Shrink();

		Assert.AreEqual(expected: 0L, stream.Length);
		CollectionAssert.AreEqual(new string?[] { null }, await ReadAtTheNextStart(stream, "a"));
	}

	[TestMethod]
	public async Task CommitsAfterAShrink_AreReadAtTheNextStartAndCanBeShrunkAgain()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		var bucket = new Bucket(storage);
		bucket.Add(key: "a", value: "1");
		await storage.CheckPoint(0);
		bucket.Add(key: "a", value: "2");
		await storage.CheckPoint(0);
		await storage.Shrink();

		bucket.Add(key: "b", value: "3");
		await storage.CheckPoint(0);
		bucket.Add(key: "a", value: "4");
		await storage.CheckPoint(0);

		CollectionAssert.AreEqual(new[] { "4", "3" }, await ReadAtTheNextStart(stream, "a", "b"));

		await storage.Shrink();

		Assert.AreEqual(expected: 14L, stream.Length, message: "One record: mark, size, 'a' = '4' and 'b' = '3' (6 bytes each).");
		CollectionAssert.AreEqual(new[] { "4", "3" }, await ReadAtTheNextStart(stream, "a", "b"));
	}

	[TestMethod]
	public async Task StorageOpenedAfterAShrink_CommitsAndShrinksOn()
	{
		var stream = new MemoryStream();

		await using (var storage = await Open(stream))
		{
			var bucket = new Bucket(storage);
			bucket.Add(key: "a", value: "1");
			await storage.CheckPoint(0);
			bucket.Add(key: "a", value: "2");
			await storage.CheckPoint(0);
			await storage.Shrink();
		}

		await using (var storage = await Open(stream))
		{
			var bucket = new Bucket(storage);
			Assert.AreEqual(expected: "2", bucket.GetString("a"));
			bucket.Add(key: "a", value: "3");
			await storage.CheckPoint(0);
			await storage.Shrink();
		}

		Assert.AreEqual(expected: 8L, stream.Length, message: "One record: mark, size, 'a' = '3' (6 bytes).");
		CollectionAssert.AreEqual(new[] { "3" }, await ReadAtTheNextStart(stream, "a"));
	}

	[TestMethod]
	public async Task ShrinkOfACompactStorage_LeavesTheStreamAsItIs()
	{
		var stream = new MemoryStream();

		await using var storage = await Open(stream);
		new Bucket(storage).Add(key: "a", value: "1");
		await storage.CheckPoint(0);
		var before = stream.ToArray();

		await storage.Shrink();

		CollectionAssert.AreEqual(before, stream.ToArray());
	}

	[TestMethod]
	public async Task StreamThatWasCutBehindACommit_IsReadUpToThatCommit()
	{
		var stream = new MemoryStream();

		await using (var storage = await Open(stream))
		{
			var bucket = new Bucket(storage);
			bucket.Add(key: "a", value: "1");
			await storage.CheckPoint(0);
			bucket.Add(key: "a", value: "2");
			await storage.CheckPoint(0);
		}

		// Each commit is 8 bytes: the second one is cut off completely.
		CollectionAssert.AreEqual(new[] { "1" }, await ReadAtTheNextStart(new MemoryStream(stream.ToArray(), index: 0, count: 8), "a"));
	}

	[TestMethod]
	public async Task ShrinkAfterACommit_WritesTheStateFromMemoryAndDoesNotReadTheStream()
	{
		var stream = new ReadCountingStream();

		await using var storage = await Open(stream);
		var bucket = new Bucket(storage);
		bucket.Add(key: "a", value: "rolled over");
		await storage.CheckPoint(1);
		bucket.Add(key: "a", value: "1");
		await storage.CheckPoint(0);
		bucket.Add(key: "a", value: "2");
		await storage.CheckPoint(0);

		await storage.Shrink();

		Assert.AreEqual(expected: 0, stream.ReadCount, message: "The state to write is in memory.");
		Assert.AreEqual(expected: 8L, stream.Length, message: "One record: mark, size, 'a' = '2' (6 bytes).");
		CollectionAssert.AreEqual(new[] { "2" }, await ReadAtTheNextStart(stream, "a"));
	}

	private static async Task<string?[]> ReadAtTheNextStart(MemoryStream stream, params string[] keys)
	{
		await using var storage = await Open(new MemoryStream(stream.ToArray()));
		var bucket = new Bucket(storage);

		return [.. keys.Select(key => bucket.GetString(key))];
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

	private sealed class ReadCountingStream : MemoryStream
	{
		public int ReadCount { get; private set; }

		public override Task<int> ReadAsync(byte[] buffer,
											int offset,
											int count,
											CancellationToken cancellationToken)
		{
			ReadCount++;

			return base.ReadAsync(buffer, offset, count, cancellationToken);
		}
	}
}
