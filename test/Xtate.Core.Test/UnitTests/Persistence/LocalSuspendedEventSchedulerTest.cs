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

using Xtate.Core.Test.DevTests;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class LocalSuspendedEventSchedulerTest
{
	private static readonly SessionId Session = SessionId.FromString("machine");

	private static readonly SendId First = SendId.FromString("first");

	private static readonly SendId Second = SendId.FromString("second");

	private readonly LogRecorder<LocalSuspendedEventScheduler> _recorder = new();

	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	private SchedulerClock _clock = new();

	[TestMethod]
	public async Task EventKeptAfterTheLogWasCompacted_IsCancelledByItsSend()
	{
		await Stay(scheduler => scheduler.TakeOver(Session, [CreateEvent(First), CreateEvent(Second)]));
		await Stay(scheduler => scheduler.CancelEvent(Session, First));

		// The host starts: only the second event is kept, and its record is numbered anew.
		await Stay(scheduler => scheduler.CancelEvent(Session, Second));

		// The host starts again: no event is kept.
		await Stay(static _ => default);

		Assert.AreEqual(expected: 0, await CountRecords());
	}

	[TestMethod]
	public async Task HostSuspendedAfterTheSchedulerWasDisposed_IsNotHinderedByIt()
	{
		var hostSignal = new SuspendSignal();

		await Stay(static _ => default, hostSignal);

		hostSignal.Suspend();

		Assert.IsTrue(hostSignal.IsSuspendRequested);
	}

	[TestMethod]
	public async Task HostSuspendedBeforeTheSchedulerStarts_HasNoDueEventAndKeepsIt()
	{
		await Stay(scheduler => scheduler.TakeOver(Session, [CreateEvent(First)]));

		// The time of the event has come while the host was down.
		_clock.Advance(TimeSpan.FromMinutes(2));

		var hostSignal = new SuspendSignal();
		hostSignal.Suspend();

		await Stay(
			static async scheduler =>
			{
				await foreach (var _ in scheduler.ReadDueEvents())
				{
					Assert.Fail("The host is suspended.");
				}
			}, hostSignal);

		Assert.AreEqual(expected: 1, await CountRecords());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task EventThatWasNotCompleted_IsDueAgainWhenTheHostStartsAgain()
	{
		await Stay(scheduler => scheduler.TakeOver(Session, [CreateEvent(First)]));

		_clock.Advance(TimeSpan.FromMinutes(2));

		await Stay(async scheduler => Assert.AreEqual(First, (await ReadDueEvent(scheduler)).Event.SendId));

		await Stay(async scheduler =>
				   {
					   var dueEvent = await ReadDueEvent(scheduler);

					   Assert.AreEqual(Session, dueEvent.SessionId);
					   Assert.AreEqual(First, dueEvent.Event.SendId);

					   await scheduler.CompleteEvent(dueEvent);
				   });

		// The host starts again: no event is kept.
		await Stay(static _ => default);

		Assert.AreEqual(expected: 0, await CountRecords());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task DueEventThatItsStateMachineCancels_IsNotToBeSentAnyMore()
	{
		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(First)]);
					   _clock.Advance(TimeSpan.FromMinutes(2));

					   var dueEvent = await ReadDueEvent(scheduler);

					   Assert.IsFalse(dueEvent.Token.IsCancellationRequested);

					   await scheduler.CancelEvent(Session, First);

					   Assert.IsTrue(dueEvent.Token.IsCancellationRequested);

					   // Too late to be completed: it is not kept already.
					   await scheduler.CompleteEvent(dueEvent);
				   });
	}

	[TestMethod]
	public async Task EventWhoseTimeIsTooFarToWaitFor_StaysKeptAndDoesNotHinderTheStart()
	{
		_clock.Advance(TimeSpan.FromDays(100));

		await Stay(scheduler => scheduler.TakeOver(Session, [CreateEvent(First)]));

		// The clock of the machine was set back while the host was down.
		_clock = new SchedulerClock();

		await Stay(static _ => default);

		var problem = _recorder.Records.Single(static record => record.Level is Level.Error);
		Assert.AreEqual(expected: 15101, problem.EventId);
		Assert.Contains(Session.Value, problem.Message!);
		Assert.AreEqual(expected: 1, await CountRecords());
	}

	[TestMethod]
	public async Task EventsHandedOverAfterTheSchedulerWasDisposed_AreKeptForTheNextHost()
	{
		await Stay(scheduler =>
				   {
					   scheduler.Dispose();

					   return scheduler.TakeOver(Session, [CreateEvent(First)]);
				   });

		Assert.AreEqual(expected: 1, await CountRecords());
	}

	/// <summary>A machine that handed nothing over has nothing to remove: it does not wait for the writes of the others.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task StorageKeepsTheEventsOfOneMachine_AnotherWithoutEventsCancelsAndEndsMeanwhile()
	{
		var other = SessionId.FromString("other");
		HangingStorage? hanging = null;

		await Stay(async scheduler =>
				   {
					   hanging!.Hang();
					   var takeOver = scheduler.TakeOver(Session, [CreateEvent(First)]).AsTask();
					   await hanging.Hangs;

					   var cancelled = scheduler.CancelEvent(other, First);
					   var ended = scheduler.MachineEnded(other);
					   var completed = cancelled.IsCompleted && ended.IsCompleted;

					   hanging.Release();
					   await takeOver;
					   await cancelled;
					   await ended;

					   Assert.IsTrue(completed);
				   }, decorate: storage => hanging = new HangingStorage(storage));

		Assert.AreEqual(expected: 1, await CountRecords());
	}

	/// <summary>A tree hands over while its machines work: one that ends before its events are written down leaves none behind.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task MachineEndsWhileItsEventsAreTakenOver_NoneStaysKept()
	{
		HangingStorage? hanging = null;

		await Stay(async scheduler =>
				   {
					   hanging!.Hang();
					   var takeOver = scheduler.TakeOver(Session, [CreateEvent(First)]).AsTask();
					   await hanging.Hangs;

					   var ended = scheduler.MachineEnded(Session).AsTask();

					   hanging.Release();
					   await takeOver;
					   await ended;
				   }, decorate: storage => hanging = new HangingStorage(storage));

		await Stay(static _ => default);
		Assert.AreEqual(expected: 0, await CountRecords());
	}

	/// <summary>The end of one machine removes its own events only, and all of them.</summary>
	[TestMethod]
	public async Task MachineEnded_ItsEventsAreRemovedAndThoseOfAnotherStayKept()
	{
		var other = SessionId.FromString("other");

		await Stay(async scheduler =>
				   {
					   await scheduler.TakeOver(Session, [CreateEvent(First), CreateEvent(Second)]);
					   await scheduler.TakeOver(other, [CreateEvent(First)]);
					   await scheduler.MachineEnded(Session);
				   });

		await Stay(static _ => default);
		Assert.AreEqual(expected: 1, await CountRecords());

		await Stay(scheduler => scheduler.CancelEvent(other, First));
		await Stay(static _ => default);
		Assert.AreEqual(expected: 0, await CountRecords());
	}

	private static async Task<DueEvent> ReadDueEvent(LocalSuspendedEventScheduler scheduler)
	{
		await foreach (var dueEvent in scheduler.ReadDueEvents())
		{
			return dueEvent;
		}

		throw new AssertFailedException("No event is due any more.");
	}

	private async Task Stay(Func<LocalSuspendedEventScheduler, ValueTask> action, SuspendSignal? hostSignal = null, Func<ITransactionalStorage, ITransactionalStorage>? decorate = null)
	{
		await using var opened = await Open();
		var storage = decorate?.Invoke(opened) ?? opened;

		// As the monitor of the host: a task that failed already fails who started it.
		var taskMonitor = new Mock<ITaskMonitor>();
		taskMonitor.Setup(static monitor => monitor.Forget(It.Is<Task>(static task => task.IsFaulted), It.IsAny<string?>())).Callback(static (Task task, string? _) => task.GetAwaiter().GetResult());

		using var scheduler = new LocalSuspendedEventScheduler
							  {
								  Storage = storage,
								  HostSuspendSignal = hostSignal ?? new SuspendSignal(),
								  TimeProvider = _clock,
								  TaskMonitor = taskMonitor.Object,
								  Logger = _recorder
							  };

		await scheduler.InitializeAsync();

		await action(scheduler);
	}

	private async Task<int> CountRecords()
	{
		await using var storage = await Open();

		return new RecordLog(storage).Read().Count();
	}

	private PersistedScheduledEvent CreateEvent(SendId sendId, int delayMs = 60_000)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(e => e.DelayMs).Returns(delayMs);
		routerEvent.SetupGet(static e => e.OriginType).Returns(new FullUri("urn:local-scheduler"));
		routerEvent.SetupGet(e => e.SendId).Returns(sendId);
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(Session);
		routerEvent.SetupGet(static e => e.Target).Returns(new FullUri("urn:target"));

		return new PersistedScheduledEvent(routerEvent.Object, _clock.GetUtcNow());
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", key: "sev");
}
