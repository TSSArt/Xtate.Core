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
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A storage whose last record was not written completely (the process ended during the write): the record is not
///     committed, what was committed before it is read.
/// </summary>
[TestClass]
public class StreamStorageTornTailDefectTest
{
	[TestMethod]
	[DataRow(1, DisplayName = "The last byte of the payload is missing")]
	[DataRow(5, DisplayName = "Most of the payload is missing")]
	[DataRow(8, DisplayName = "The whole payload is missing")]
	public async Task LastRecordCutInThePayload_IsDroppedAndEarlierDataIsRead(int missingBytes)
	{
		var bytes = await TwoCommits(secondValue: "v2");

		await AssertOnlyTheFirstCommitIsRead(WithoutTheLast(bytes, missingBytes));
	}

	[TestMethod]
	public async Task LastRecordCutBeforeTheSizeField_IsDroppedAndEarlierDataIsRead()
	{
		var bytes = await TwoCommits(secondValue: "v2");

		// The second record is: mark (1 byte), size (1 byte), payload (8 bytes).
		await AssertOnlyTheFirstCommitIsRead(WithoutTheLast(bytes, count: 9));
	}

	[TestMethod]
	public async Task LastRecordCutInsideTheSizeField_IsDroppedAndEarlierDataIsRead()
	{
		var value = new string(c: 'x', count: 200);
		var bytes = await TwoCommits(value);

		// The second record is: mark (1 byte), size (2 bytes), payload (207 bytes).
		await AssertOnlyTheFirstCommitIsRead(WithoutTheLast(bytes, count: 208));
	}

	private static byte[] WithoutTheLast(byte[] bytes, int count) => [.. bytes.Take(bytes.Length - count)];

	private static async Task<byte[]> TwoCommits(string secondValue)
	{
		var stream = new MemoryStream();
		await using var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);
		bucket.Add(key: "k1", value: "v1");
		await storage.CheckPoint(0);
		bucket.Add(key: "k2", secondValue);
		await storage.CheckPoint(0);

		return stream.ToArray();
	}

	private static async Task AssertOnlyTheFirstCommitIsRead(byte[] bytes)
	{
		var stream = new MemoryStream();
		stream.Write(bytes, offset: 0, bytes.Length);

		await using var storage = CreateStorage(stream);
		await storage.InitializeAsync();
		var bucket = new Bucket(storage);

		Assert.AreEqual(expected: "v1", bucket.GetString("k1"));
		Assert.IsNull(bucket.GetString("k2"));

		// The next commit is appended behind the first one, not behind the torn record.
		bucket.Add(key: "k3", value: "v3");
		await storage.CheckPoint(0);

		await using var next = CreateStorage(new MemoryStream(stream.ToArray()));
		await next.InitializeAsync();
		var nextBucket = new Bucket(next);

		Assert.AreEqual(expected: "v1", nextBucket.GetString("k1"));
		Assert.IsNull(nextBucket.GetString("k2"));
		Assert.AreEqual(expected: "v3", nextBucket.GetString("k3"));
	}

	private static StreamStorage CreateStorage(Stream stream) =>
		new(stream, disposeStream: false)
		{
			InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
			InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
			Logger = Mock.Of<ILogger<StreamStorage>>()
		};
}
