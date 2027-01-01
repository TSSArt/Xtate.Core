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

using System.Threading;
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     An item that the channel accepted is kept until its reader has dealt with it: a process that stops in between
///     finds the item again when it opens the storage.
/// </summary>
[TestClass]
public class PersistedChannelCrashDefectTest
{
	private const string Partition = "p";

	private const string StorageKey = "evt";

	[TestMethod]
	[Timeout(30000)]
	public async Task ItemWrittenWhileAReaderWaits_IsStillThereAfterACrash()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

		var waiting = channel.Reader.WaitToReadAsync(timeout.Token).AsTask();
		await channel.Writer.WriteAsync(item: "accepted", timeout.Token);
		Assert.IsTrue(await waiting);

		// The process stops here: the write has returned, nobody has taken the item.
		var reopened = await OpenChannel(await storageProvider.Copy());

		Assert.AreEqual(expected: 1, reopened.Reader.Count);
		Assert.AreEqual(expected: "accepted", await reopened.Reader.ReadAsync(timeout.Token));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task StoredItemThatAReaderWasToldAbout_IsStillThereAfterACrash()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

		await channel.Writer.WriteAsync(item: "stored", timeout.Token);
		Assert.IsTrue(await channel.Reader.WaitToReadAsync(timeout.Token));

		// The process stops here: the reader knows that an item is there and has not taken it.
		var reopened = await OpenChannel(await storageProvider.Copy());

		Assert.AreEqual(expected: 1, reopened.Reader.Count);
		Assert.AreEqual(expected: "stored", await reopened.Reader.ReadAsync(timeout.Token));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ItemHandedToAWaitingReaderAndNotTakenBeforeCompletion_IsStillThereWhenTheStorageIsOpenedAgain()
	{
		var storageProvider = new CrashStorage();
		var channel = await OpenChannel(storageProvider);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

		var waiting = channel.Reader.WaitToReadAsync(timeout.Token).AsTask();
		await channel.Writer.WriteAsync(item: "accepted", timeout.Token);
		Assert.IsTrue(await waiting);
		Assert.IsTrue(channel.Writer.TryComplete());

		var reopened = await OpenChannel(await storageProvider.Copy());

		Assert.AreEqual(expected: 1, reopened.Reader.Count);
		Assert.AreEqual(expected: "accepted", await reopened.Reader.ReadAsync(timeout.Token));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task EventDispatchedWhileTheReaderWaits_IsReadFirstAfterACrash()
	{
		var storageProvider = new CrashStorage();
		var queue = new PersistedEventQueue(await storageProvider.GetTransactionalStorage(Partition, section: null, StorageKey)) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };

		var waiting = queue.WaitToEvent().AsTask();
		await queue.Dispatch(Event("accepted"), CancellationToken.None);
		Assert.IsTrue(await waiting);

		// The process stops here: the dispatch has returned, the event is not read.
		await using var reopened = new PersistedEventQueue(await (await storageProvider.Copy()).GetTransactionalStorage(Partition, section: null, StorageKey))
								   { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };
		await reopened.Dispatch(Event("later"), CancellationToken.None);

		Assert.IsTrue(await reopened.WaitToEvent());
		Assert.IsTrue(reopened.TryReadEvent(out var first));
		Assert.AreEqual(expected: "accepted", first.Name.ToString());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task StoredEventThatTheReaderWasToldAbout_IsReadFirstAfterACrash()
	{
		var storageProvider = new CrashStorage();
		var queue = new PersistedEventQueue(await storageProvider.GetTransactionalStorage(Partition, section: null, StorageKey)) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };

		await queue.Dispatch(Event("stored"), CancellationToken.None);
		Assert.IsTrue(await queue.WaitToEvent());

		// The process stops here: the reader knows that an event is there and has not read it.
		await using var reopened = new PersistedEventQueue(await (await storageProvider.Copy()).GetTransactionalStorage(Partition, section: null, StorageKey))
								   { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };
		await reopened.Dispatch(Event("later"), CancellationToken.None);

		Assert.IsTrue(await reopened.WaitToEvent());
		Assert.IsTrue(reopened.TryReadEvent(out var first));
		Assert.AreEqual(expected: "stored", first.Name.ToString());
	}

	private static IncomingEvent Event(string name) => new(new EventEntity(name)) { Type = EventType.External };

	private static async Task<PersistedChannel<string>> OpenChannel(IStorageProvider storageProvider) =>
		new(
			await storageProvider.GetTransactionalStorage(Partition, section: null, StorageKey),
			static (bucket, item) => bucket.Add(key: "value", item),
			static bucket => bucket.GetString("value")!);
}
