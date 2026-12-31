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
using Xtate.Core.Test.DevTests;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     Which kept event <see cref="LocalSuspendedEventScheduler.CompleteEvent" /> removes: exactly the one the host
///     completes, whatever else the scheduler keeps for the same state machine and send.
/// </summary>
[TestClass]
public class LocalSuspendedEventSchedulerCompleteEventTest
{
	private static readonly SessionId Session = SessionId.FromString("machine");

	private static readonly SessionId OtherSession = SessionId.FromString("other-machine");

	private static readonly SendId First = SendId.FromString("first");

	private static readonly SendId Second = SendId.FromString("second");

	private readonly SchedulerClock _clock = new();

	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	[TestMethod]
	[Timeout(30000)]
	public async Task OneOfTwoEventsOfTheSameSessionAndSendCompleted_TheOtherIsDueAgainAfterTheHostStartsAgain()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(Session, First), CreateEvent(Session, First)]);
					   _clock.Advance(TimeSpan.FromMinutes(2));

					   var dueEvents = await ReadDueEvents(scheduler, count: 2);

					   await scheduler.CompleteEvent(dueEvents[0]);

					   // The event that is not completed is still to be sent.
					   Assert.IsFalse(dueEvents[1].Token.IsCancellationRequested);
				   });

		Assert.AreEqual(expected: 1, await CountKept());

		await Stay(async scheduler =>
				   {
					   var dueEvents = await ReadDueEvents(scheduler, count: 1);

					   Assert.AreEqual(Session, dueEvents[0].SessionId);
					   Assert.AreEqual(First, dueEvents[0].Event.SendId);

					   await scheduler.CompleteEvent(dueEvents[0]);
				   });

		Assert.AreEqual(expected: 0, await CountKept());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task EventCompleted_EventsOfOtherSendsAndOtherSessionsStayKept()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(Session, First), CreateEvent(Session, Second)]);
					   await scheduler.TakeOver(OtherSession, [CreateEvent(OtherSession, First)]);
					   _clock.Advance(TimeSpan.FromMinutes(2));

					   var dueEvents = await ReadDueEvents(scheduler, count: 3);

					   await scheduler.CompleteEvent(dueEvents.Single(static dueEvent => dueEvent.SessionId == Session && dueEvent.Event.SendId == First));
				   });

		await Stay(async scheduler =>
				   {
					   var dueEvents = await ReadDueEvents(scheduler, count: 2);

					   CollectionAssert.AreEquivalent(
						   new[] { "machine/second", "other-machine/first" },
						   dueEvents.Select(static dueEvent => dueEvent.SessionId.Value + "/" + dueEvent.Event.SendId?.Value).ToArray());
				   });
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task CancellingOneSession_OnlyTheOtherSessionsSendIsDueAfterRestart()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(Session, First)]);
					   await scheduler.TakeOver(OtherSession, [CreateEvent(OtherSession, First)]);
					   _clock.Advance(TimeSpan.FromMinutes(2));

					   var due = await ReadDueEvents(scheduler, count: 2);
					   await scheduler.CancelEvent(Session, First);

					   Assert.IsTrue(due.Single(static item => item.SessionId == Session).Token.IsCancellationRequested);
					   Assert.IsFalse(due.Single(static item => item.SessionId == OtherSession).Token.IsCancellationRequested);
				   });

		Assert.AreEqual(expected: 1, await CountKept());

		await Stay(async scheduler =>
				   {
					   var remaining = (await ReadDueEvents(scheduler, count: 1)).Single();
					   Assert.AreEqual(OtherSession, remaining.SessionId);
					   Assert.AreEqual(First, remaining.Event.SendId);
					   await scheduler.CompleteEvent(remaining);
				   });

		Assert.AreEqual(expected: 0, await CountKept());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task EventCompletedTwice_SecondTimeChangesNothing()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(Session, First), CreateEvent(Session, First)]);
					   _clock.Advance(TimeSpan.FromMinutes(2));

					   var dueEvents = await ReadDueEvents(scheduler, count: 2);

					   await scheduler.CompleteEvent(dueEvents[0]);
					   await scheduler.CompleteEvent(dueEvents[0]);
				   });

		Assert.AreEqual(expected: 1, await CountKept());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task CancelledEventCompleted_ChangesNothing()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(Session, First), CreateEvent(Session, Second)]);
					   _clock.Advance(TimeSpan.FromMinutes(2));

					   var dueEvents = await ReadDueEvents(scheduler, count: 2);
					   var cancelled = dueEvents.Single(static dueEvent => dueEvent.Event.SendId == First);

					   await scheduler.CancelEvent(Session, First);
					   await scheduler.CompleteEvent(cancelled);
				   });

		// The event of the other send is kept still.
		Assert.AreEqual(expected: 1, await CountKept());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task EventTheSchedulerNeverKeptCompleted_ChangesNothing()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(Session, First)]);

					   // The same session and send as the kept event, but not the event the scheduler gave out.
					   await scheduler.CompleteEvent(new DueEvent(Session, CreateEvent(Session, First), CancellationToken.None));
				   });

		Assert.AreEqual(expected: 1, await CountKept());
	}

	/// <summary>The events the scheduler keeps when a host starts over its storage: read as the next host reads them.</summary>
	private async Task<int> CountKept()
	{
		var kept = 0;

		await Stay(_ => default);

		await using var storage = await Open();

		foreach (var _ in new RecordLog(storage).Read())
		{
			kept++;
		}

		return kept;
	}

	private static async Task<List<DueEvent>> ReadDueEvents(LocalSuspendedEventScheduler scheduler, int count)
	{
		List<DueEvent> dueEvents = [];

		await foreach (var dueEvent in scheduler.ReadDueEvents())
		{
			dueEvents.Add(dueEvent);

			if (dueEvents.Count == count)
			{
				return dueEvents;
			}
		}

		throw new AssertFailedException($"Only {dueEvents.Count} of {count} events are due.");
	}

	private async Task Stay(Func<LocalSuspendedEventScheduler, ValueTask> action)
	{
		await using var storage = await Open();

		using var scheduler = new LocalSuspendedEventScheduler
							  {
								  Storage = storage,
								  HostSuspendSignal = new SuspendSignal(),
								  TimeProvider = _clock,
								  TaskMonitor = Mock.Of<ITaskMonitor>(),
								  Logger = Mock.Of<ILogger<LocalSuspendedEventScheduler>>()
							  };

		await scheduler.InitializeAsync();

		await action(scheduler);
	}

	private PersistedScheduledEvent CreateEvent(SessionId sessionId, SendId sendId)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.DelayMs).Returns(60_000);
		routerEvent.SetupGet(static e => e.OriginType).Returns(new FullUri("urn:local-scheduler"));
		routerEvent.SetupGet(e => e.SendId).Returns(sendId);
		routerEvent.SetupGet(e => e.SenderServiceId).Returns(sessionId);
		routerEvent.SetupGet(static e => e.Target).Returns(new FullUri("urn:target"));

		return new PersistedScheduledEvent(routerEvent.Object, _clock.GetUtcNow());
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", section: null, key: "sev");
}
