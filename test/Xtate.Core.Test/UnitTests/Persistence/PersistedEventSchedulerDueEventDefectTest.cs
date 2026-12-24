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

/// <summary>
///     A delayed event that is kept is sent at least once. <see cref="PersistedEventScheduler" /> removes a due event from
///     the storage once its send has ended: a removal that fails, or a process that ends during the send, leaves the event
///     kept for the next resume. A send that failed is not tried again.
/// </summary>
[TestClass]
public class PersistedEventSchedulerDueEventDefectTest
{
	private static readonly FullUri RouterType = new("urn:due-event");

	[TestMethod]
	[Timeout(30000)]
	public async Task StorageFailsOnceWhenTheEventIsDue_TheEventIsStillSent()
	{
		await using var storage = new TestTransactionalStorage();
		var sendId = SendId.FromString("due-while-storage-fails");
		var router = CreateRouter();
		var clock = new SchedulerClock();
		var monitor = new CapturingTaskMonitor();
		await using var scheduler = CreateScheduler(storage, router.Object, monitor, clock);
		await scheduler.InitializeAsync();
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, sendId), CancellationToken.None);

		storage.FailNextCheckpoint = true;
		clock.Advance(TimeSpan.FromMinutes(1));
		await WhenEnded(monitor);

		router.Verify(candidate => candidate.Dispatch(It.Is<IRouterEvent>(routerEvent => routerEvent.SendId == sendId), It.IsAny<CancellationToken>()), Times.Once);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ProcessEndsWhileTheDueEventIsBeingSent_TheNextSchedulerSendsIt()
	{
		await using var storage = new TestTransactionalStorage();
		var sendId = SendId.FromString("interrupted-send");
		var sendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstRouter = CreateRouter();

		firstRouter.Setup(router => router.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()))
				   .Returns((IRouterEvent _, CancellationToken token) => NeverSent(sendStarted, token));

		var firstMonitor = new CapturingTaskMonitor();
		var firstScheduler = CreateScheduler(storage, firstRouter.Object, firstMonitor, new SchedulerClock());
		await firstScheduler.InitializeAsync();
		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, sendId), CancellationToken.None);
		await sendStarted.Task;
		await firstScheduler.DisposeAsync();
		await WhenEnded(firstMonitor);

		var resumedRouter = CreateRouter();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumedScheduler = CreateScheduler(storage, resumedRouter.Object, resumedMonitor, new SchedulerClock());
		await resumedScheduler.InitializeAsync();
		await WhenEnded(resumedMonitor);

		resumedRouter.Verify(candidate => candidate.Dispatch(It.Is<IRouterEvent>(routerEvent => routerEvent.SendId == sendId), It.IsAny<CancellationToken>()), Times.Once);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task SendOfTheDueEventFails_TheEventIsRemovedAndNotSentAgain()
	{
		await using var storage = new TestTransactionalStorage();
		var sendId = SendId.FromString("failed-send");
		var firstRouter = CreateRouter();

		firstRouter.Setup(router => router.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()))
				   .Returns(ValueTask.FromException(new InvalidOperationException("The target cannot be reached.")));

		var firstMonitor = new CapturingTaskMonitor();
		var firstScheduler = CreateScheduler(storage, firstRouter.Object, firstMonitor, new SchedulerClock());
		await firstScheduler.InitializeAsync();
		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, sendId), CancellationToken.None);
		await WhenEnded(firstMonitor);
		await firstScheduler.DisposeAsync();

		var resumedRouter = CreateRouter();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumedScheduler = CreateScheduler(storage, resumedRouter.Object, resumedMonitor, new SchedulerClock());
		await resumedScheduler.InitializeAsync();
		await WhenEnded(resumedMonitor);

		resumedRouter.Verify(candidate => candidate.Dispatch(It.Is<IRouterEvent>(routerEvent => routerEvent.SendId == sendId), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task SendOfTheDueEventTimesOut_TheEventIsRemovedAndNotSentAgain()
	{
		await using var storage = new TestTransactionalStorage();
		var sendId = SendId.FromString("timed-out-send");
		var firstRouter = CreateRouter();

		// The target does not answer in time: its client cancels the send, neither the event nor the scheduler is cancelled.
		firstRouter.Setup(router => router.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()))
				   .Returns(ValueTask.FromException(new TaskCanceledException("The target did not answer in time.")));

		var firstMonitor = new CapturingTaskMonitor();
		var firstScheduler = CreateScheduler(storage, firstRouter.Object, firstMonitor, new SchedulerClock());
		await firstScheduler.InitializeAsync();
		await firstScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, sendId), CancellationToken.None);
		await WhenEnded(firstMonitor);
		await firstScheduler.DisposeAsync();

		var resumedRouter = CreateRouter();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumedScheduler = CreateScheduler(storage, resumedRouter.Object, resumedMonitor, new SchedulerClock());
		await resumedScheduler.InitializeAsync();
		await WhenEnded(resumedMonitor);

		resumedRouter.Verify(candidate => candidate.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	/// <summary>Waits until every delayed event of the scheduler was sent, dropped or cancelled, however that ended.</summary>
	private static async Task WhenEnded(CapturingTaskMonitor monitor)
	{
		foreach (var task in monitor.Tasks.ToArray())
		{
			try
			{
				await task;
			}
			catch
			{
				// How it ended is not asked here.
			}
		}
	}

	private static async ValueTask NeverSent(TaskCompletionSource sendStarted, CancellationToken token)
	{
		sendStarted.TrySetResult();

		await Task.Delay(Timeout.InfiniteTimeSpan, token);
	}

	private static Mock<IEventRouter> CreateRouter()
	{
		var router = new Mock<IEventRouter>();
		router.Setup(candidate => candidate.CanHandle(RouterType)).Returns(true);

		return router;
	}

	private static IRouterEvent CreateRouterEvent(int delayMs, SendId sendId)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.DelayMs).Returns(delayMs);
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.OriginType).Returns(RouterType);
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.SendId).Returns(sendId);
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.SenderServiceId).Returns(SessionId.FromString("sender"));
		routerEvent.SetupGet(static scheduledEvent => scheduledEvent.Target).Returns(new FullUri("urn:target"));

		return routerEvent.Object;
	}

	private static PersistedEventScheduler CreateScheduler(ITransactionalStorage storage,
														   IEventRouter router,
														   CapturingTaskMonitor monitor,
														   TimeProvider clock) =>
		new()
		{
			Storage = storage,
			EventRouters = [router],
			LoggerBase = Mock.Of<ILogger<InProcEventScheduler>>(),
			Logger = Mock.Of<ILogger<PersistedEventScheduler>>(),
			TaskMonitor = monitor,
			DisposeToken = new DisposeToken(),
			TimeProvider = clock
		};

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

	/// <summary>A storage that outlives its scheduler, and whose next write fails when asked.</summary>
	private sealed class TestTransactionalStorage : ITransactionalStorage
	{
		private readonly InMemoryStorage _storage = new(writeOnly: false);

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
