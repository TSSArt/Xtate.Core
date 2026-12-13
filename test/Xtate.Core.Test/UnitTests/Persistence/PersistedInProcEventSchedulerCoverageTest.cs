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
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class PersistedEventSchedulerCoverageTest
{
	private const int RemoveFailedEventId = 15802;

	[TestMethod]
	public async Task CompactionKeepsSurvivingEventsAndNextRecord()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:persistent-scheduler");
		var survivingId = SendId.FromString("surviving-event");
		var canceledId = SendId.FromString("canceled-event");
		var addedAfterCompactionId = SendId.FromString("added-after-compaction");
		var firstScheduler = CreateScheduler(storage, CreateRouter(type).Object, new CapturingTaskMonitor());
		await firstScheduler.InitializeAsync();

		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, survivingId), CancellationToken.None);
		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, canceledId), CancellationToken.None);
		await firstScheduler.CancelEvent(canceledId, CancellationToken.None);
		await firstScheduler.DisposeAsync();

		var resumedMonitor = new CapturingTaskMonitor();
		var resumedScheduler = CreateScheduler(storage, CreateRouter(type).Object, resumedMonitor);
		await resumedScheduler.InitializeAsync();

		Assert.HasCount(expected: 1, resumedMonitor.Tasks);

		await resumedScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, addedAfterCompactionId), CancellationToken.None);
		await resumedScheduler.DisposeAsync();

		var finalMonitor = new CapturingTaskMonitor();
		await using var finalScheduler = CreateScheduler(storage, CreateRouter(type).Object, finalMonitor);
		await finalScheduler.InitializeAsync();

		Assert.HasCount(expected: 2, finalMonitor.Tasks);
	}

	[TestMethod]
	public async Task DispatchStartRemovesPersistedEventBeforeSchedulerDisposal()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:persistent-scheduler");
		var sendId = SendId.FromString("interrupted-dispatch");
		var dispatchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstRouter = CreateRouter(type);
		firstRouter
			.Setup(router => router.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()))
			.Returns((IRouterEvent _, CancellationToken cancellationToken) => WaitUntilCancelled(dispatchStarted, cancellationToken));
		var firstScheduler = CreateScheduler(storage, firstRouter.Object, new CapturingTaskMonitor());
		await firstScheduler.InitializeAsync();

		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, type, sendId), CancellationToken.None);
		var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		await dispatchStarted.Task.WaitAsync(cts.Token);
		await firstScheduler.DisposeAsync();

		Assert.AreEqual(expected: 2, storage.CheckPointCount);

		var resumedRouter = CreateRouter(type);
		await using var resumedScheduler = CreateScheduler(storage, resumedRouter.Object, new CapturingTaskMonitor());
		await resumedScheduler.InitializeAsync();

		resumedRouter.Verify(
			router => router.Dispatch(It.Is<IRouterEvent>(routerEvent => routerEvent.SendId == sendId), It.IsAny<CancellationToken>()),
			Times.Never);
	}

	[TestMethod]
	public async Task CancelEventCheckpointsAllEventsWithSameSendIdAsSingleBatch()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:persistent-scheduler");
		var sendId = SendId.FromString("shared-send-id");
		await using var scheduler = CreateScheduler(storage, CreateRouter(type).Object, new CapturingTaskMonitor());
		await scheduler.InitializeAsync();

		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId), CancellationToken.None);
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId), CancellationToken.None);
		await scheduler.CancelEvent(sendId, CancellationToken.None);

		Assert.AreEqual(expected: 3, storage.CheckPointCount);
	}

	[TestMethod]
	public async Task RestartDispatchesMissedEventsAndReschedulesFutureEvents()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:persistent-scheduler");
		var missedId = SendId.FromString("missed-event");
		var futureId = SendId.FromString("future-event");
		var firstRouter = CreateRouter(type);
		var clock = new SchedulerClock();
		var firstScheduler = CreateScheduler(storage, firstRouter.Object, new CapturingTaskMonitor(), clock);
		await firstScheduler.InitializeAsync();

		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, missedId), CancellationToken.None);
		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 180_000, type, futureId), CancellationToken.None);
		await firstScheduler.DisposeAsync();

		Assert.AreEqual(expected: 2, storage.CheckPointCount);

		clock.Advance(TimeSpan.FromMinutes(2));
		var resumedRouter = CreateRouter(type);
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumedScheduler = CreateScheduler(storage, resumedRouter.Object, resumedMonitor, clock);
		await resumedScheduler.InitializeAsync();

		Assert.HasCount(expected: 2, resumedMonitor.Tasks);
		resumedRouter.Verify(
			router => router.Dispatch(It.Is<IRouterEvent>(scheduledEvent => scheduledEvent.SendId == missedId), It.IsAny<CancellationToken>()),
			Times.Once);
		resumedRouter.Verify(
			router => router.Dispatch(It.Is<IRouterEvent>(scheduledEvent => scheduledEvent.SendId == futureId), It.IsAny<CancellationToken>()),
			Times.Never);

		clock.Advance(TimeSpan.FromSeconds(59));
		resumedRouter.Verify(
			router => router.Dispatch(It.Is<IRouterEvent>(scheduledEvent => scheduledEvent.SendId == futureId), It.IsAny<CancellationToken>()),
			Times.Never);

		clock.Advance(TimeSpan.FromSeconds(1));
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		await Task.WhenAll(resumedMonitor.Tasks).WaitAsync(timeout.Token);
		resumedRouter.Verify(
			router => router.Dispatch(It.Is<IRouterEvent>(scheduledEvent => scheduledEvent.SendId == futureId), It.IsAny<CancellationToken>()),
			Times.Once);

		var finalMonitor = new CapturingTaskMonitor();
		await using var finalScheduler = CreateScheduler(storage, CreateRouter(type).Object, finalMonitor, clock);
		await finalScheduler.InitializeAsync();

		Assert.IsEmpty(finalMonitor.Tasks);
	}

	[TestMethod]
	public async Task DueEventThatCannotBeRemovedFromTheStorage_IsLoggedAsAnErrorWithItsSendIdAndNotSent()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:removal-fails");
		var sendId = SendId.FromString("not-removed-send");
		var router = CreateRouter(type);
		var clock = new SchedulerClock();
		var recorder = new LogRecorder<PersistedEventScheduler>();
		await using var scheduler = CreateScheduler(storage, router.Object, new CapturingTaskMonitor(), clock, recorder);
		await scheduler.InitializeAsync();
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId), CancellationToken.None);

		storage.FailNextCheckpoint = true;
		clock.Advance(TimeSpan.FromMinutes(1));
		await recorder.WaitFor(RemoveFailedEventId);

		var record = recorder.Records.Single();
		Assert.AreEqual(Level.Error, record.Level);
		Assert.Contains(substring: "not-removed-send", record.Message);
		Assert.IsInstanceOfType<InvalidOperationException>(record.Entity);
		router.Verify(static candidate => candidate.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestMethod]
	public async Task FailedScheduleCheckpointRollsBackAndRetryCanBeRestored()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:rollback");
		var monitor = new CapturingTaskMonitor();
		var scheduler = CreateScheduler(storage, CreateRouter(type).Object, monitor);
		await scheduler.InitializeAsync();
		storage.FailNextCheckpoint = true;
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await scheduler.ScheduleEvent(
																	   CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("failed")), CancellationToken.None));
		Assert.IsEmpty(monitor.Tasks);
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("retry")), CancellationToken.None);
		await scheduler.DisposeAsync();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumed = CreateScheduler(storage, CreateRouter(type).Object, resumedMonitor);
		await resumed.InitializeAsync();
		Assert.HasCount(expected: 1, resumedMonitor.Tasks);
	}

	[TestMethod]
	public async Task FailedCancellationCheckpointPreservesEventForRestart()
	{
		await using var storage = new TestTransactionalStorage();
		var type = new FullUri("urn:rollback");
		var sendId = SendId.FromString("preserved");
		var scheduler = CreateScheduler(storage, CreateRouter(type).Object, new CapturingTaskMonitor());
		await scheduler.InitializeAsync();
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId), CancellationToken.None);
		storage.FailNextCheckpoint = true;
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await scheduler.CancelEvent(sendId, CancellationToken.None));
		await scheduler.DisposeAsync();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumed = CreateScheduler(storage, CreateRouter(type).Object, resumedMonitor);
		await resumed.InitializeAsync();
		Assert.HasCount(expected: 1, resumedMonitor.Tasks);
	}

	private static Mock<IEventRouter> CreateRouter(FullUri type)
	{
		var router = new Mock<IEventRouter>();
		router.Setup(candidate => candidate.CanHandle(type)).Returns(true);

		return router;
	}

	private static async ValueTask WaitUntilCancelled(TaskCompletionSource dispatchStarted, CancellationToken cancellationToken)
	{
		dispatchStarted.SetResult();

		await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
	}

	private static IRouterEvent CreateRouterEvent(int delayMs, FullUri type, SendId sendId)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.DelayMs).Returns(delayMs);
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.OriginType).Returns(type);
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.SendId).Returns(sendId);
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.SenderServiceId).Returns(SessionId.FromString("sender"));
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.Target).Returns(new FullUri("urn:target"));

		return routerEvent.Object;
	}

	private static PersistedEventScheduler CreateScheduler(ITransactionalStorage storage,
														   IEventRouter router,
														   CapturingTaskMonitor monitor,
														   TimeProvider? clock = null,
														   ILogger<PersistedEventScheduler>? logger = null)
	{
		var timeProvider = clock ?? new SchedulerClock();

		return new PersistedEventScheduler
			   {
				   Storage = storage,
				   EventRouters = [router],
				   LoggerBase = Mock.Of<ILogger<InProcEventScheduler>>(),
				   Logger = logger ?? Mock.Of<ILogger<PersistedEventScheduler>>(),
				   TaskMonitor = monitor,
				   DisposeToken = new DisposeToken(),
				   TimeProvider = timeProvider
			   };
	}

	private sealed class CapturingTaskMonitor : ITaskMonitor
	{
		public List<Task> Tasks { get; } = [];

	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) => Tasks.Add(task);

		public void Forget(ValueTask valueTask, string? operation) => Tasks.Add(valueTask.AsTask());

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) => Tasks.Add(valueTask.AsTask());

	#endregion
	}

	private sealed class TestTransactionalStorage : ITransactionalStorage
	{
		private readonly InMemoryStorage _storage = new(writeOnly: false);

		private int _checkPointCount;

		public int CheckPointCount => _checkPointCount;

		public bool FailNextCheckpoint { get; set; }

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => ValueTask.CompletedTask;

	#endregion

	#region Interface IDisposable

		public void Dispose() { }

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => _storage.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _storage.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => _storage.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => _storage.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public ValueTask CheckPoint(int level)
		{
			Interlocked.Increment(ref _checkPointCount);

			if (FailNextCheckpoint)
			{
				FailNextCheckpoint = false;

				throw new InvalidOperationException("checkpoint failed");
			}

			return ValueTask.CompletedTask;
		}

		public ValueTask Shrink() => ValueTask.CompletedTask;

	#endregion
	}
}
