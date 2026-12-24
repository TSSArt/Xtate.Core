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

using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     An item leaves the storage of the channel only when its owner says it has dealt with it durably (
///     <c>PersistedChannel.Consumed</c>).
///     Consuming writes nothing by itself: the cells of consumed items are removed with the next item stored, and the
///     owner
///     passes its number again to a channel opened over the storage.
/// </summary>
[TestClass]
public class PersistedChannelConsumedTest
{
	private const string Partition = "p";

	private const string StorageKey = "evt";

	[TestMethod]
	[Timeout(30000)]
	public async Task ItemReadButNotConsumed_IsReadAgainByAChannelOpenedOverACopyOfTheStorage()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);

		await channel.Writer.WriteAsync("one");
		Assert.IsTrue(channel.Reader.TryRead(out var item));
		Assert.AreEqual(expected: "one", item);

		var reopened = await OpenChannel(await storageProvider.Copy());

		Assert.AreEqual(expected: 1, reopened.Reader.Count);
		Assert.AreEqual(expected: "one", await reopened.Reader.ReadAsync());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task AfterConsumed_TheNextWriteRemovesTheConsumedItems()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);

		await channel.Writer.WriteAsync("one");
		await channel.Writer.WriteAsync("two");
		Assert.AreEqual(expected: "one", await channel.Reader.ReadAsync());
		channel.Consumed(channel.LastRead);
		await channel.Writer.WriteAsync("three");

		var reopened = await OpenChannel(await storageProvider.Copy());

		Assert.AreEqual(expected: 2, reopened.Reader.Count);
		Assert.AreEqual(expected: "two", await reopened.Reader.ReadAsync());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task Consumed_WritesNothingByItself()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);

		await channel.Writer.WriteAsync("one");
		Assert.AreEqual(expected: "one", await channel.Reader.ReadAsync());
		channel.Consumed(channel.LastRead);

		var reopened = await OpenChannel(await storageProvider.Copy());

		Assert.AreEqual(expected: 1, reopened.Reader.Count);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ConsumedOnAReopenedChannel_SkipsTheItemsUpToTheNumber()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);

		await channel.Writer.WriteAsync("one");
		await channel.Writer.WriteAsync("two");
		await channel.Writer.WriteAsync("three");

		var copy = await storageProvider.Copy();
		var reopened = await OpenChannel(copy);
		Assert.AreEqual(expected: 3, reopened.Reader.Count);

		reopened.Consumed(2);

		Assert.AreEqual(expected: 1, reopened.Reader.Count);
		Assert.AreEqual(expected: 2, reopened.LastRead);
		Assert.AreEqual(expected: "three", await reopened.Reader.ReadAsync());
		Assert.AreEqual(expected: 3, reopened.LastRead);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task Count_CountsTheUnreadItemsOnly()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);

		await channel.Writer.WriteAsync("one");
		await channel.Writer.WriteAsync("two");
		await channel.Writer.WriteAsync("three");
		Assert.AreEqual(expected: 3, channel.Reader.Count);

		Assert.IsTrue(channel.Reader.TryRead(out _));

		Assert.AreEqual(expected: 2, channel.Reader.Count);
		Assert.AreEqual(expected: 1, channel.LastRead);
	}

	private static async Task<PersistedChannel<string>> OpenChannel(IStorageProvider storageProvider) =>
		new(
			await storageProvider.GetTransactionalStorage(Partition, StorageKey),
			static (bucket, item) => bucket.Add(key: "value", item),
			static bucket => bucket.GetString("value")!);
}
