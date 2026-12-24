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
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     The storage of the external queue holds the events that are not processed yet, not every event the state machine
///     has got in its life.
/// </summary>
[TestClass]
public class PersistedEventQueueGrowthDefectTest
{
	[TestMethod]
	public async Task ProcessedEvents_DoNotStayInTheStorage()
	{
		var stream = new MemoryStream();
		await using var queue = new PersistedEventQueue(await OpenStorage(stream)) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };

		for (var i = 0; i < 1000; i++)
		{
			await queue.Dispatch(Event("processed"), CancellationToken.None);
			Assert.IsTrue(queue.TryReadEvent(out _));
			queue.ConsumedEvents(queue.LastReadEvent);
		}

		await queue.Dispatch(Event("waiting"), CancellationToken.None);

		Assert.IsLessThan(upperBound: 10_000L, stream.Length, message: "One event waits: the thousand processed ones are not kept.");

		await using var reopened = new PersistedEventQueue(await OpenStorage(new MemoryStream(stream.ToArray()))) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };
		reopened.ConsumedEvents(queue.LastReadEvent);

		Assert.AreEqual(expected: 1, reopened.Count);
		Assert.IsTrue(await reopened.WaitToEvent());
		Assert.IsTrue(reopened.TryReadEvent(out var waiting));
		Assert.AreEqual(expected: "waiting", waiting.Name.ToString());
	}

	[TestMethod]
	public async Task ProcessedEventsOfAQueueThatIsOpenedOften_DoNotStayInTheStorage()
	{
		var stream = new MemoryStream();
		var consumed = 0;

		for (var stay = 0; stay < 200; stay++)
		{
			await using var queue = new PersistedEventQueue(await OpenStorage(stream)) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() };
			queue.ConsumedEvents(consumed);

			for (var i = 0; i < 5; i++)
			{
				await queue.Dispatch(Event("processed"), CancellationToken.None);
				Assert.IsTrue(queue.TryReadEvent(out _));
				queue.ConsumedEvents(consumed = queue.LastReadEvent);
			}
		}

		Assert.IsLessThan(upperBound: 10_000L, stream.Length, message: "A machine that is suspended after every few events does not keep them all.");
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ShrinkWithNothingToGiveBack_DoesNotWaitForAnItemThatIsBeingStored()
	{
		var storage = new HangingStorage(new MemoryTransactionalStorage());
		var channel = new PersistedChannel<string>(storage, static (bucket, item) => bucket.Add(Bucket.RootKey, item), static bucket => bucket.GetString(Bucket.RootKey)!);
		await channel.Writer.WriteAsync("first");
		await channel.Shrink();

		storage.Hang();
		var second = channel.Writer.WriteAsync("second").AsTask();
		await storage.Hangs;

		var shrink = channel.Shrink();

		Assert.IsTrue(shrink.IsCompletedSuccessfully, message: "The writer of the first item does not wait for the second one.");
		storage.Release();
		await second;
	}

	[TestMethod]
	public async Task QueueDisposedDuringAShrink_IsNotReportedAsAFailure()
	{
		var recorder = new LogRecorder<PersistedEventQueue>();
		var storage = new MemoryTransactionalStorage();
		var queue = new PersistedEventQueue(storage) { Logger = recorder };
		storage.OnShrink = async () =>
						   {
							   await queue.DisposeAsync();

							   throw new OperationCanceledException();
						   };

		await queue.Dispatch(Event("last"), CancellationToken.None);

		Assert.AreEqual(expected: 1, storage.ShrinkCount);
		Assert.IsEmpty(recorder.Records);
	}

	[TestMethod]
	public async Task StorageThatCannotBeShrunk_KeepsTheEventAndIsReported()
	{
		var recorder = new LogRecorder<PersistedEventQueue>();
		var storage = new MemoryTransactionalStorage { OnShrink = static () => throw new IOException("shrink") };
		await using var queue = new PersistedEventQueue(storage) { Logger = recorder };

		for (var i = 0; i < 100; i++)
		{
			await queue.Dispatch(Event("event"), CancellationToken.None);
			Assert.IsTrue(queue.TryReadEvent(out _));
			queue.ConsumedEvents(queue.LastReadEvent);
		}

		Assert.HasCount(expected: 2, recorder.Records);
		Assert.IsTrue(recorder.Records.All(static record => record.Level == Level.Warning));
		Assert.AreEqual(expected: 2, storage.ShrinkCount, message: "With the first event, and after as many removed events as a shrink waits for.");
	}

	private static async ValueTask<StreamStorage> OpenStorage(Stream stream)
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

	private static IncomingEvent Event(string name) => new() { Name = EventName.FromString(name), Type = EventType.External };
}
