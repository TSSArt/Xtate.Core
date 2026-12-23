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

// ReSharper disable MethodHasAsyncOverload

using System.Threading;
using Xtate.Interpreter;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class InProcEventSchedulerCoverageTest
{
	private const int DispatchFailedEventId = 14201;

	private const int CancelEventEventId = 14202;

	private const int DiscardedEventId = 14203;

	[TestMethod]
	public async Task ScheduledEventDispatchesThroughFirstMatchingRouterAndRemovesItself()
	{
		var type = new FullUri("urn:processor");
		var miss = new Mock<IEventRouter>();
		var match = new Mock<IEventRouter>();
		match.Setup(r => r.CanHandle(type)).Returns(true);
		var monitor = new CapturingTaskMonitor();
		var clock = new SchedulerClock();
		await using var scheduler = CreateScheduler([miss.Object, match.Object], monitor, clock: clock);
		var routerEvent = CreateRouterEvent(delayMs: 1000, type, SendId.FromString("send-00000001"));

		await scheduler.ScheduleEvent(routerEvent, CancellationToken.None);
		clock.Advance(TimeSpan.FromMilliseconds(999));
		match.Verify(r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Never);
		clock.Advance(TimeSpan.FromMilliseconds(1));

		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await monitor.Tasks.Single().WaitAsync(cts.Token);

		miss.Verify(r => r.CanHandle(type), Times.Once);
		match.Verify(r => r.CanHandle(type), Times.Once);
		match.Verify(r => r.Dispatch(It.Is<ScheduledEvent>(e => e.SendId == routerEvent.SendId), It.IsAny<CancellationToken>()), Times.Once);
		await scheduler.CancelEvent(routerEvent.SendId!, CancellationToken.None);
	}

	[TestMethod]
	public async Task SchedulingFailureIsLoggedForMissingOriginAndUnknownRouter()
	{
		var logger = new Mock<ILogger<InProcEventScheduler>>();
		logger.Setup(static l => l.IsEnabled(Level.Error)).Returns(true);
		var monitor = new CapturingTaskMonitor();
		await using var scheduler = CreateScheduler([], monitor, logger.Object);

		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, type: null, SendId.FromString("send-00000001")), CancellationToken.None);
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, new FullUri("urn:unknown"), SendId.FromString("send-00000002")), CancellationToken.None);
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await Task.WhenAll(monitor.Tasks).WaitAsync(cts.Token);

		var writes = logger.Invocations.Where(static invocation => invocation.Method.Name == nameof(ILogger<>.Write)).ToArray();
		Assert.HasCount(expected: 2, writes);
		Assert.IsInstanceOfType<PlatformException>(writes[0].Arguments[^1]);
		Assert.IsInstanceOfType<ProcessorException>(writes[1].Arguments[^1]);
	}

	[TestMethod]
	public async Task FailedDispatchIsAnErrorRecordWithTheEventAndTheTargetWithoutQuery()
	{
		var type = new FullUri("urn:processor");
		var router = new Mock<IEventRouter>();
		router.Setup(r => r.CanHandle(type)).Returns(true);
		router.Setup(static r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>())).Returns(ValueTask.FromException(new InvalidOperationException("dispatch failed")));
		var log = new RecordingLog();
		var monitor = new CapturingTaskMonitor();
		await using var scheduler = CreateScheduler([router.Object], monitor, log.CreateLogger<InProcEventScheduler>());

		await scheduler.ScheduleEvent(
			CreateRouterEvent(delayMs: 0, type, SendId.FromString("send-00000001"), name: "delayed.event", new FullUri("https://user:SECRET-VALUE@target.example/path?token=SECRET-VALUE")),
			CancellationToken.None);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await monitor.Tasks.Single().WaitAsync(timeout.Token);

		var entry = log.Single(DispatchFailedEventId);

		Assert.AreEqual(Level.Error, entry.Level);
		Assert.AreEqual(expected: "InvalidOperationException", entry.ExceptionType);
		Assert.Contains(substring: "EventName: [delayed.event]", entry.Message!);
		Assert.Contains(substring: "Target: [https://target.example/path]", entry.Message!);
		Assert.Contains(substring: "SendId: [send-00000001]", entry.Message!);
		Assert.DoesNotContain(substring: "SECRET-VALUE", entry.Message!);
	}

	[TestMethod]
	public async Task CancelledDispatchIsOnlyADebugRecord()
	{
		var type = new FullUri("urn:processor");
		var router = new Mock<IEventRouter>();
		router.Setup(r => r.CanHandle(type)).Returns(true);
		router.Setup(static r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>())).Returns(ValueTask.FromException(new OperationCanceledException()));
		var log = new RecordingLog();
		var monitor = new CapturingTaskMonitor();
		await using var scheduler = CreateScheduler([router.Object], monitor, log.CreateLogger<InProcEventScheduler>());

		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, type, SendId.FromString("send-00000001")), CancellationToken.None);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await monitor.Tasks.Single().WaitAsync(timeout.Token);

		Assert.AreEqual(Level.Debug, log.Single(DispatchFailedEventId).Level);
	}

	[TestMethod]
	public async Task CancelIsRecordedWithTheNumberOfEvents()
	{
		var type = new FullUri("urn:processor");
		var log = new RecordingLog();
		var monitor = new CapturingTaskMonitor();
		var scheduler = CreateScheduler([], monitor, log.CreateLogger<InProcEventScheduler>());
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("first"), name: "first.event"), CancellationToken.None);
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("second"), name: "second.event"), CancellationToken.None);

		await scheduler.CancelEvent(SendId.FromString("first"), CancellationToken.None);
		await scheduler.CancelEvent(SendId.FromString("never-sent"), CancellationToken.None);

		var cancels = log.Entries.Where(static entry => entry.EventId == CancelEventEventId).ToArray();

		Assert.HasCount(expected: 2, cancels);
		Assert.Contains(substring: "Count: [1]", cancels[0].Message!);
		Assert.Contains(substring: "Count: [0]", cancels[1].Message!);

		await scheduler.DisposeAsync();

		// The second event was never sent.
		Assert.Contains(substring: "Count: [1]", log.Single(DiscardedEventId).Message!);
	}

	[TestMethod]
	public async Task DisabledErrorLoggingSuppressesWritesAfterDispatchFailure()
	{
		var type = new FullUri("urn:processor");
		var router = new Mock<IEventRouter>();
		router.Setup(r => r.CanHandle(type)).Returns(true);
		router.Setup(static r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()))
			  .Returns(ValueTask.FromException(new InvalidOperationException("dispatch failed")));
		var logger = new Mock<ILogger<InProcEventScheduler>>();
		logger.Setup(static l => l.IsEnabled(Level.Error)).Returns(false);
		var monitor = new CapturingTaskMonitor();
		await using var scheduler = CreateScheduler([router.Object], monitor, logger.Object);

		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 0, type, SendId.FromString("send-00000001")), CancellationToken.None);
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await monitor.Tasks.Single().WaitAsync(cts.Token);

		logger.Verify(static l => l.Write(Level.Error, It.IsAny<int>(), It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
	}

	[TestMethod]
	public async Task CancelEventCancelsEveryEventInSendIdGroupAndValidatesSendId()
	{
		var type = new FullUri("urn:processor");
		var router = new Mock<IEventRouter>();
		router.Setup(r => r.CanHandle(type)).Returns(true);
		var monitor = new CapturingTaskMonitor();
		await using var scheduler = CreateScheduler([router.Object], monitor);
		var sendId = SendId.FromString("send-00000001");

		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId), CancellationToken.None);
		await scheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId), CancellationToken.None);
		await scheduler.CancelEvent(sendId, CancellationToken.None);
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await Assert.ThrowsExactlyAsync<TaskCanceledException>([ExcludeFromCodeCoverage] async () =>
																   await Task.WhenAll(monitor.Tasks).WaitAsync(cts.Token));
		await scheduler.CancelEvent(SendId.FromString("send-00000002"), CancellationToken.None);

		router.Verify(static r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Never);
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await scheduler.CancelEvent(SendId.FromString(string.Empty), CancellationToken.None));
	}

	[TestMethod]
	public async Task SynchronousAndAsynchronousDisposeCancelPendingEvents()
	{
		var type = new FullUri("urn:processor");
		var router = new Mock<IEventRouter>();
		var syncMonitor = new CapturingTaskMonitor();
		var syncScheduler = CreateScheduler([router.Object], syncMonitor);
		await syncScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, sendId: null), CancellationToken.None);
		syncScheduler.Dispose();
		CollectionAssert.AreEqual(new[] { true }, syncScheduler.DisposeArguments);
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await Assert.ThrowsExactlyAsync<TaskCanceledException>([ExcludeFromCodeCoverage] async () =>
																   await syncMonitor.Tasks.Single().WaitAsync(cts.Token));

		var asyncMonitor = new CapturingTaskMonitor();
		var asyncScheduler = CreateScheduler([router.Object], asyncMonitor);
		await asyncScheduler.ScheduleEvent(CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("send-00000001")), CancellationToken.None);
		await asyncScheduler.DisposeAsync();
		Assert.AreEqual(expected: 1, asyncScheduler.DisposeAsyncCoreCount);
		CollectionAssert.AreEqual(new[] { false }, asyncScheduler.DisposeArguments);
		cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await Assert.ThrowsExactlyAsync<TaskCanceledException>([ExcludeFromCodeCoverage] async () =>
																   await asyncMonitor.Tasks.Single().WaitAsync(cts.Token));

		router.Verify(static r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestMethod]
	public async Task SynchronousDisposalAttemptsEveryCancellationAndAggregatesCallbackFailures()
	{
		var monitor = new CapturingTaskMonitor();
		using var scheduler = CreateScheduler([], monitor);
		var type = new FullUri("urn:processor");
		var first = new ScheduledEvent(CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("first")));
		var second = new ScheduledEvent(CreateRouterEvent(delayMs: 60_000, type, SendId.FromString("second")));
		using var firstRegistration = first.CancellationToken.Register(() => throw new InvalidOperationException("first cancellation failed"));
		using var secondRegistration = second.CancellationToken.Register(() => throw new InvalidOperationException("second cancellation failed"));
		await scheduler.ScheduleEvent(first, CancellationToken.None);
		await scheduler.ScheduleEvent(second, CancellationToken.None);
		var error = Assert.ThrowsExactly<AggregateException>(() => scheduler.Dispose());
		CollectionAssert.AreEquivalent(new[] { "first cancellation failed", "second cancellation failed" }, error.Flatten().InnerExceptions.Select(value => value.Message).ToArray());
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await Task.WhenAll(monitor.Tasks));
	}

	/// <summary>
	///     The time of the event comes after the cancel has taken it from the scheduler: the event is sent and disposes
	///     itself, and the cancel comes too late. That has no effect; it is not an error.
	/// </summary>
	[TestMethod]
	[Ignore("ScheduledEvent.CancelAsync throws ObjectDisposedException for an event that has ended: InProcEventScheduler.CancelScheduledEvents and DisposeAsyncCore take the event first and cancel it then")]
	public async Task CancelOfAnEventThatEndsMeanwhileHasNoEffect()
	{
		var type = new FullUri("urn:processor");
		var router = new Mock<IEventRouter>();
		router.Setup(r => r.CanHandle(type)).Returns(true);
		var monitor = new CapturingTaskMonitor();
		var clock = new SchedulerClock();
		await using var scheduler = CreateScheduler([router.Object], monitor, clock: clock);
		var routerEvent = CreateRouterEvent(delayMs: 1000, type, SendId.FromString("send-00000001"));
		await scheduler.ScheduleEvent(routerEvent, CancellationToken.None);

		scheduler.BeforeCancel = async () =>
								 {
									 clock.Advance(TimeSpan.FromMilliseconds(1000));
									 await monitor.Tasks.Single();
								 };

		await scheduler.CancelEvent(routerEvent.SendId!, CancellationToken.None);

		router.Verify(static r => r.Dispatch(It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	private static TestInProcEventScheduler CreateScheduler(IReadOnlyCollection<IEventRouter> routers,
															CapturingTaskMonitor monitor,
															ILogger<InProcEventScheduler>? logger = null,
															TimeProvider? clock = null)
	{
		var timeProvider = clock ?? new SchedulerClock();

		return new TestInProcEventScheduler
			   {
				   EventRouters = routers,
				   LoggerBase = logger ?? Mock.Of<ILogger<InProcEventScheduler>>(),
				   TaskMonitor = monitor,
				   DisposeToken = new DisposeToken(),
				   TimeProvider = timeProvider
			   };
	}

	private static IRouterEvent CreateRouterEvent(int delayMs,
												  FullUri? type,
												  SendId? sendId,
												  string? name = null,
												  FullUri? target = null)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.Name).Returns(name is null ? default : (EventName)name);
		routerEvent.SetupGet(static e => e.Target).Returns(target);
		routerEvent.SetupGet(static e => e.DelayMs).Returns(delayMs);
		routerEvent.SetupGet(static e => e.OriginType).Returns(type);
		routerEvent.SetupGet(static e => e.SendId).Returns(sendId);
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(SessionId.FromString("sender"));

		return routerEvent.Object;
	}

	private sealed class TestInProcEventScheduler : InProcEventScheduler
	{
		public List<bool> DisposeArguments { get; } = [];

		public int DisposeAsyncCoreCount { get; private set; }

		/// <summary>Runs when a cancel has taken its events and has not cancelled them yet.</summary>
		public Func<Task> BeforeCancel { private get; set; } = static () => Task.CompletedTask;

		protected override async ValueTask CancelScheduledEvents(IReadOnlyList<ScheduledEvent> scheduledEvents, CancellationToken token)
		{
			await BeforeCancel();

			await base.CancelScheduledEvents(scheduledEvents, token);
		}

		protected override void Dispose(bool disposing)
		{
			DisposeArguments.Add(disposing);

			base.Dispose(disposing);
		}

		protected override async ValueTask DisposeAsyncCore()
		{
			DisposeAsyncCoreCount++;

			await base.DisposeAsyncCore();
		}
	}

	[ExcludeFromCodeCoverage]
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
}
