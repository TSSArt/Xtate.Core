// Copyright © 2019-2027 Sergii Artemenko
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

using System.Globalization;
using System.IO;
using System.Threading;
using Xtate.Class;
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Internal;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     What a host that suspends its trees on demand does with a kept delayed event whose time has come, seen from
///     outside: the labels its state machines reach, what the scheduler is told, what the next host finds kept, and
///     the records of <see cref="OnDemandStateMachineHost" />. Nothing here stands in for the scope manager or the
///     directory of the host.
/// </summary>
[TestClass]
public class OnDemandHostDueEventTest
{
	private const int SendFailedEventId = 15652;

	private const int MachineUnknownEventId = 15653;

	private const int RefusedEventId = 15654;

	private const int SentNotRemovedEventId = 15655;

	private const int KeptEventsLoadedEventId = 15106;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="wait">
								     <state id="wait">
								       <onentry>
								         <log label="entered" />
								         <send id="late-send" event="late" delay="3600s" />
								       </onentry>
								       <transition event="late"><log label="late" /></transition>
								       <transition event="ping"><log label="ping" /></transition>
								     </state>
								   </scxml>
								   """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DueEventOfSuspendedTree_IsSentByItsMachineAndThenCompleted_TheNextHostKeepsNothing()
	{
		var sessionId = SessionId.FromString(@"due-event-sent");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run.Clock, sessionId);

			Assert.AreEqual(expected: 0, run.Labels.Count(@"late"));

			await AdvanceBy(run.Clock, TimeSpan.FromHours(1), run.Labels.WaitFor(label: @"late", count: 1));
			await run.Scheduler.WaitForCompleted(count: 1);

			Assert.AreSequenceEqual(["due-event-sent/late-send"], run.Scheduler.Completed);
			Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));
			Assert.IsEmpty(run.HostRecords.Problems);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await run.SchedulerRecords.WaitFor(KeptEventsLoadedEventId);

			Assert.Contains(substring: "Events: [0]", run.SchedulerRecords.Records.Single(static record => record.EventId == KeptEventsLoadedEventId).Message ?? "");
			Assert.AreEqual(expected: 1, run.Labels.Count(@"late"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DueEventOfAMachineTheDirectoryDoesNotKnow_IsDroppedCompletedAndRecordedAsAWarning()
	{
		var sessionId = SessionId.FromString(@"due-event-unknown-machine");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartHost(container);

			// The scheduler keeps an event of a machine that ended: nothing told the scheduler.
			var scheduler = await container.GetRequiredService<ISuspendedEventScheduler>();
			await scheduler.TakeOver(sessionId, [CreateEvent(sessionId, SendId.FromString(@"left-over-send"), run.Clock)]);

			await run.Clock.AdvanceUntil(run.Scheduler.WaitForCompleted(count: 1), TimeSpan.FromMinutes(1));

			Assert.AreSequenceEqual(["due-event-unknown-machine/left-over-send"], run.Scheduler.Completed);

			var problem = run.HostRecords.Problems.Single();

			Assert.AreEqual(Level.Warning, problem.Level);
			Assert.AreEqual(MachineUnknownEventId, problem.EventId);
			Assert.Contains(substring: "due-event-unknown-machine", problem.Message ?? "");
			Assert.Contains(substring: "left-over-send", problem.Message ?? "");

			// Nothing was brought to memory for it.
			Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await run.SchedulerRecords.WaitFor(KeptEventsLoadedEventId);

			Assert.Contains(substring: "Events: [0]", run.SchedulerRecords.Records.Single(static record => record.EventId == KeptEventsLoadedEventId).Message ?? "");

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	/// <summary>
	///     The tree of the machine left the memory, but its end is not known to the directory yet: its previous stay is not
	///     over, and the event is refused until it is.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DueEventRefusedWhileThePreviousStayOfItsTreeIsNotOver_IsTriedAgainEachSecondAndSentWhenTheStayIsOver()
	{
		var sessionId = SessionId.FromString(@"due-event-refused");
		var run = new Run { HoldsTreeSuspended = true };

		await using var container = run.CreateContainer();
		var scopeManager = await StartHost(container);

		await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await run.Labels.WaitFor(label: @"entered", count: 1);

		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		// The idle tree leaves the memory, and the directory does not answer that it is suspended.
		await run.Clock.AdvanceUntil(run.Directory.SuspendedAsked, IdleTimeout);

		run.Clock.Advance(TimeSpan.FromHours(1));

		var becameDue = run.Clock.GetUtcNow();

		for (var attempt = 1; attempt <= 10; attempt++)
		{
			await run.Clock.AdvanceUntil(run.HostRecords.WaitFor(RefusedEventId, attempt), TimeSpan.FromSeconds(1));
		}

		Assert.AreEqual(expected: 0, run.Labels.Count(@"late"));
		Assert.IsEmpty(run.Scheduler.Completed);

		var refused = run.HostRecords.Records.Where(static record => record.EventId == RefusedEventId).Take(10).ToArray();

		Assert.AreSequenceEqual(
			[Level.Debug, Level.Debug, Level.Debug, Level.Debug, Level.Debug, Level.Debug, Level.Debug, Level.Debug, Level.Debug, Level.Warning],
			refused.Select(static record => record.Level).ToArray());

		Assert.Contains(substring: "Attempts: [1]", refused[0].Message ?? "");
		Assert.Contains(substring: "Attempts: [10]", refused[9].Message ?? "");
		Assert.Contains(substring: "due-event-refused", refused[9].Message ?? "");
		Assert.Contains(substring: "late-send", refused[9].Message ?? "");

		// The first try when the event became due, and each next one a second after the one before.
		Assert.AreSequenceEqual(
			[
				TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6),
				TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(9)
			],
			run.HostRecords.TimesOf(RefusedEventId).Take(10).Select(time => time - becameDue).ToArray());

		run.Directory.ReleaseSuspended();
		await tree.Ended;

		await run.Clock.AdvanceUntil(run.Labels.WaitFor(label: @"late", count: 1), TimeSpan.FromSeconds(1));
		await run.Scheduler.WaitForCompleted(count: 1);

		Assert.AreSequenceEqual(["due-event-refused/late-send"], run.Scheduler.Completed);
		Assert.AreEqual(expected: 1, run.Labels.Count(@"late"));
		Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));
		Assert.IsEmpty(run.HostRecords.Records.Where(static record => record.Level == Level.Error));

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DueEventWhoseMachineCannotBeResumed_StaysKeptIsRecordedAsAnErrorAndIsSentByTheNextHost()
	{
		var sessionId = SessionId.FromString(@"due-event-send-fails");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run.Clock, sessionId);

			// The time of the event comes, and the storage of its machine cannot be opened.
			var openFailed = run.Storage.FailNextOpen(@"sm-" + sessionId);
			await AdvanceBy(run.Clock, TimeSpan.FromHours(1), openFailed);
			await run.HostRecords.WaitFor(SendFailedEventId, count: 1);

			var problem = run.HostRecords.Problems.Single();

			Assert.AreEqual(Level.Error, problem.Level);
			Assert.AreEqual(SendFailedEventId, problem.EventId);
			Assert.Contains(substring: "due-event-send-fails", problem.Message ?? "");
			Assert.Contains(substring: "late-send", problem.Message ?? "");
			Assert.IsInstanceOfType<IOException>(problem.Entity);
			Assert.IsEmpty(run.Scheduler.Completed);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		Assert.AreEqual(expected: 0, run.Labels.Count(@"late"));

		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await run.Labels.WaitFor(label: @"late", count: 1);
			await run.Scheduler.WaitForCompleted(count: 1);

			Assert.AreSequenceEqual(["due-event-send-fails/late-send"], run.Scheduler.Completed);
			Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task SentEventWhoseRemovalIsNotWritten_IsRecordedAsAWarningAndSentAgainByTheNextHost()
	{
		var sessionId = SessionId.FromString(@"due-event-not-removed");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run.Clock, sessionId);

			run.Scheduler.FailsNextComplete = true;
			await AdvanceBy(run.Clock, TimeSpan.FromHours(1), run.Labels.WaitFor(label: @"late", count: 1));
			await run.HostRecords.WaitFor(SentNotRemovedEventId, count: 1);

			var problem = run.HostRecords.Problems.Single();

			Assert.AreEqual(Level.Warning, problem.Level);
			Assert.AreEqual(SentNotRemovedEventId, problem.EventId);
			Assert.Contains(substring: "due-event-not-removed", problem.Message ?? "");
			Assert.Contains(substring: "late-send", problem.Message ?? "");
			Assert.AreEqual(expected: 1, run.Labels.Count(@"late"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		// The scheduler keeps the event still: at least once, not at most once.
		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await run.Labels.WaitFor(label: @"late", count: 2);
			await run.Scheduler.WaitForCompleted(count: 1);

			Assert.AreSequenceEqual(["due-event-not-removed/late-send"], run.Scheduler.Completed);
			Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspended_KeptEventIsNotDueAnyMoreAndTheNextHostSendsIt()
	{
		var sessionId = SessionId.FromString(@"due-event-host-suspended");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run.Clock, sessionId);

			Assert.AreEqual(expected: 1, run.Clock.PendingTimers);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();

			// Nothing waits for the time of the event any more: when it comes, nothing happens in this host.
			Assert.AreEqual(expected: 0, run.Clock.PendingTimers);

			run.Clock.Advance(TimeSpan.FromHours(2));

			Assert.AreEqual(expected: 0, run.Labels.Count(@"late"));
			Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));
			Assert.IsEmpty(run.Scheduler.Completed);
		}

		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await run.Labels.WaitFor(label: @"late", count: 1);
			await run.Scheduler.WaitForCompleted(count: 1);

			Assert.AreEqual(expected: 1, run.Labels.Count(@"late"));
			Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStopped_EventThatBecomesDueAfterwardsIsNotSentAndTheNextHostSendsIt()
	{
		var sessionId = SessionId.FromString(@"due-event-host-stopped");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run.Clock, sessionId);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Stop();

			// The time of the event comes: the host that stopped reads no due event.
			run.Clock.Advance(TimeSpan.FromHours(2));

			Assert.AreEqual(expected: 0, run.Clock.PendingTimers);
			Assert.AreEqual(expected: 0, run.Labels.Count(@"late"));
			Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));
			Assert.IsEmpty(run.Scheduler.Completed);
		}

		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await run.Labels.WaitFor(label: @"late", count: 1);
			await run.Scheduler.WaitForCompleted(count: 1);

			Assert.AreEqual(expected: 1, run.Labels.Count(@"late"));
			Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	/// <summary>Whoever takes the host from the container can stop the one that was started.</summary>
	[TestMethod]
	public async Task HostTakenFromTheContainerTwice_IsTheSameHost()
	{
		await using var container = new Run().CreateContainer();

		Assert.AreSame(await container.GetRequiredService<IPersistedStateMachineHost>(), await container.GetRequiredService<IPersistedStateMachineHost>());
	}

	/// <summary>The scheduler outlives the stop of the host: what became due meanwhile waits for the host that reads next.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStoppedAndStartedAgainInTheSameProcess_SendsTheEventThatBecameDueMeanwhile()
	{
		var sessionId = SessionId.FromString(@"due-event-host-started-again");
		var run = new Run();

		await using var container = run.CreateContainer();
		await StartAndLetSuspend(container, run.Clock, sessionId);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Stop();

		run.Clock.Advance(TimeSpan.FromHours(2));

		Assert.AreEqual(expected: 0, run.Labels.Count(@"late"));

		await host.Start();

		var sent = run.Labels.WaitFor(label: @"late", count: 1);

		await run.Clock.AdvanceUntil(sent, TimeSpan.FromSeconds(1));
		await sent;
		await run.Scheduler.WaitForCompleted(count: 1);

		Assert.AreSequenceEqual(["due-event-host-started-again/late-send"], run.Scheduler.Completed);
		Assert.AreEqual(expected: 1, run.Labels.Count(@"late"));
		Assert.AreEqual(expected: 1, run.Labels.Count(@"entered"));

		await host.Suspend();
	}

	/// <summary>
	///     Lets the time pass at once, and then as much as it takes until <paramref name="task" /> completed: an event that
	///     its machine does not take yet is tried again each second.
	/// </summary>
	private static async Task AdvanceBy(SchedulerClock clock, TimeSpan elapsed, Task task)
	{
		clock.Advance(elapsed);

		await clock.AdvanceUntil(task, TimeSpan.FromSeconds(1));
	}

	/// <summary>
	///     Starts the host and the machine and lets its idle time pass: it is suspended, and its delayed event is with
	///     the scheduler.
	/// </summary>
	private static async Task StartAndLetSuspend(Container container, SchedulerClock clock, SessionId sessionId)
	{
		var scopeManager = await StartHost(container);
		var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		var result = stay.GetResult().AsTask();

		await clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);
		await tree.Ended;
	}

	private static async Task<IStateMachineScopeManager> StartHost(Container container)
	{
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		return await container.GetRequiredService<IStateMachineScopeManager>();
	}

	private static PersistedScheduledEvent CreateEvent(SessionId sessionId, SendId sendId, SchedulerClock clock)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.DelayMs).Returns(60_000);
		routerEvent.SetupGet(static e => e.OriginType).Returns(new FullUri("urn:local-scheduler"));
		routerEvent.SetupGet(e => e.SendId).Returns(sendId);
		routerEvent.SetupGet(e => e.SenderServiceId).Returns(sessionId);
		routerEvent.SetupGet(static e => e.Target).Returns(new FullUri("urn:target"));

		return new PersistedScheduledEvent(routerEvent.Object, clock.GetUtcNow());
	}

	/// <summary>What the hosts of one test share, one after another: the storage, the clock and what is observed.</summary>
	private sealed class Run
	{
		public SchedulerClock Clock { get; } = new();

		public Labels Labels { get; } = new();

		public OpenFailingStorage Storage { get; } = new(new StateMachinePersistenceTest.TestStorage());

		/// <summary>Whether the directory of the next host answers that a tree is suspended only when it is released.</summary>
		public bool HoldsTreeSuspended { get; init; }

		/// <summary>The records of the host that was made last.</summary>
		public HostRecorder HostRecords { get; private set; } = null!;

		/// <summary>The records of the scheduler of the host that was made last.</summary>
		public LogRecorder<LocalSuspendedEventScheduler> SchedulerRecords { get; private set; } = new();

		/// <summary>What the scheduler of the host that was made last was told.</summary>
		public SchedulerProbe Scheduler { get; private set; } = null!;

		/// <summary>The directory of the host that was made last.</summary>
		public HeldDirectory Directory { get; private set; } = null!;

		public Container CreateContainer()
		{
			HostRecords = new HostRecorder(Clock);
			SchedulerRecords = new LogRecorder<LocalSuspendedEventScheduler>();

			return Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																							{
																								services.AddConstant<IStorageProvider>(Storage);
																								services.AddConstant(
																									Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																								services.AddConstant(Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
																								services.AddConstant<ILogController>(Labels);
																								services.AddConstant<TimeProvider>(Clock);
																								services.AddConstant<ILogger<OnDemandStateMachineHost>>(HostRecords);
																								services.AddConstant<ILogger<LocalSuspendedEventScheduler>>(SchedulerRecords);
																								services.AddSharedDecorator<ISuspendedEventScheduler>(
																									SharedWithin.Container, (_, scheduler) => Scheduler = new SchedulerProbe(scheduler));
																								services.AddSharedDecorator<IStateMachineDirectory>(
																									SharedWithin.Container,
																									(_, directory) => Directory = new HeldDirectory(directory, HoldsTreeSuspended));
																							});
		}
	}

	/// <summary>The records of the host, with a wait for the n-th record of an event id.</summary>
	private sealed class HostRecorder(TimeProvider clock) : ILogger<OnDemandStateMachineHost>
	{
		private readonly Signal _changed = new();

		private readonly List<(Level Level, int EventId, string? Message, object? Entity)> _records = [];

		private readonly List<(int EventId, DateTimeOffset Time)> _times = [];

		public IReadOnlyList<(Level Level, int EventId, string? Message, object? Entity)> Records
		{
			get
			{
				lock (_records)
				{
					return [.. _records];
				}
			}
		}

		/// <summary>The records at Warning and Error.</summary>
		public IReadOnlyList<(Level Level, int EventId, string? Message, object? Entity)> Problems => [.. Records.Where(static record => record.Level is Level.Warning or Level.Error)];

	#region Interface ILogger

		public bool IsEnabled(Level level) => true;

		public IFormatProvider FormatProvider => CultureInfo.InvariantCulture;

	#endregion

	#region Interface ILogger<OnDemandStateMachineHost>

		public ValueTask Write(Level level, int eventId, string? message) => Add(level, eventId, message, entity: null);

		public ValueTask Write<TEntity>(Level level,
										int eventId,
										string? message,
										TEntity entity) =>
			Add(level, eventId, message, entity);

		public ValueTask Write(Level level, int eventId, LoggingInterpolatedStringHandler formattedMessage) => Add(level, eventId, formattedMessage.ToString(out _), entity: null);

		public ValueTask Write<TEntity>(Level level,
										int eventId,
										LoggingInterpolatedStringHandler formattedMessage,
										TEntity entity) =>
			Add(level, eventId, formattedMessage.ToString(out _), entity);

	#endregion

		/// <summary>The time of the clock at which each record with the event id was written.</summary>
		public IReadOnlyList<DateTimeOffset> TimesOf(int eventId)
		{
			lock (_records)
			{
				return [.. _times.Where(entry => entry.EventId == eventId).Select(static entry => entry.Time)];
			}
		}

		public Task WaitFor(int eventId, int count) => _changed.WaitFor(() => Records.Count(record => record.EventId == eventId) >= count, () => $"record {eventId} #{count}");

		private ValueTask Add(Level level,
							  int eventId,
							  string? message,
							  object? entity)
		{
			lock (_records)
			{
				_records.Add((level, eventId, message, entity));
				_times.Add((eventId, clock.GetUtcNow()));
			}

			_changed.Raise();

			return default;
		}
	}

	/// <summary>
	///     Stands before the scheduler of the host: tells which events were completed, and fails a completion when asked
	///     to.
	/// </summary>
	private sealed class SchedulerProbe(ISuspendedEventScheduler scheduler) : ISuspendedEventScheduler
	{
		private readonly Signal _changed = new();

		private readonly List<string> _completed = [];

		/// <summary>While set, the next completion is not written: it fails, like a storage that fails once.</summary>
		public bool FailsNextComplete { get; set; }

		/// <summary>The events that were completed, as <c>session/send</c>.</summary>
		public IReadOnlyList<string> Completed
		{
			get
			{
				lock (_completed)
				{
					return [.. _completed];
				}
			}
		}

	#region Interface ISuspendedEventScheduler

		public IAsyncEnumerable<DueEvent> ReadDueEvents() => scheduler.ReadDueEvents();

		public async ValueTask CompleteEvent(DueEvent dueEvent)
		{
			if (FailsNextComplete)
			{
				FailsNextComplete = false;

				throw new IOException(@"Transient storage failure.");
			}

			await scheduler.CompleteEvent(dueEvent);

			lock (_completed)
			{
				_completed.Add(dueEvent.SessionId.Value + "/" + dueEvent.Event.SendId?.Value);
			}

			_changed.Raise();
		}

		public ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents) => scheduler.TakeOver(sessionId, scheduledEvents);

		public ValueTask CancelEvent(SessionId sessionId, SendId sendId) => scheduler.CancelEvent(sessionId, sendId);

		public ValueTask MachineEnded(SessionId sessionId) => scheduler.MachineEnded(sessionId);

	#endregion

		public Task WaitForCompleted(int count) => _changed.WaitFor(() => Completed.Count >= count, () => $"completed event #{count}");
	}

	/// <summary>
	///     Stands before the directory of the host: when asked to, it answers that a tree is suspended only after its
	///     release.
	/// </summary>
	private sealed class HeldDirectory(IStateMachineDirectory directory, bool holdsTreeSuspended) : IStateMachineDirectory
	{
		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _suspendedAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>Completes when the directory was told that a tree is suspended, answered or not.</summary>
		public Task SuspendedAsked => _suspendedAsked.Task;

	#region Interface IStateMachineDirectory

		public IAsyncEnumerable<SessionId> ReadLostTrees() => directory.ReadLostTrees();

		public IAsyncEnumerable<SessionId> ReadUnfinishedTrees() => directory.ReadUnfinishedTrees();

		public ValueTask<bool> Claim(SessionId rootSessionId, SessionId sessionId) => directory.Claim(rootSessionId, sessionId);

		public ValueTask<SessionId?> FindRoot(SessionId sessionId) => directory.FindRoot(sessionId);

		public ValueTask MachineEnded(SessionId sessionId) => directory.MachineEnded(sessionId);

		public ValueTask ResumeFailed(SessionId rootSessionId, bool nothingKept) => directory.ResumeFailed(rootSessionId, nothingKept);

		public async ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle)
		{
			_suspendedAsked.TrySetResult();

			if (holdsTreeSuspended)
			{
				await _released.Task;
			}

			await directory.TreeSuspended(rootSessionId, sessionIds, idle);
		}

	#endregion

		public void ReleaseSuspended() => _released.TrySetResult();
	}

	/// <summary>A storage whose next open in a partition fails once when a test asks for it, like a transient I/O error.</summary>
	private sealed class OpenFailingStorage(IStorageProvider inner) : IStorageProvider
	{
		private TaskCompletionSource? _openFails;

		private string? _openFailsIn;

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			if (partition == _openFailsIn && section is null && Interlocked.Exchange(ref _openFails, value: null) is { } openFails)
			{
				openFails.SetResult();

				throw new IOException(@"Transient storage failure.");
			}

			return inner.GetTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion

		/// <summary>The next storage of the root opened in the partition is not opened. The task completes when that happened.</summary>
		public Task FailNextOpen(string partition)
		{
			var openFails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			_openFailsIn = partition;
			Volatile.Write(ref _openFails, openFails);

			return openFails.Task;
		}
	}
}
