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
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     What happens to a tree of state machines between the two stages of its suspend, and what it tells of itself when it
///     ended: the behaviour <see cref="StateMachineTreeIdleTest" /> does not pin.
/// </summary>
[TestClass]
public class StateMachineTreeStagesTest
{
	private const int SuspendGivenUpEventId = 15703;

	private static readonly SessionId Root = SessionId.FromString(@"root");

	private static readonly SessionId Child = SessionId.FromString(@"child");

	private static readonly SessionId Other = SessionId.FromString(@"other");

	private static readonly InvokeId Invoke = InvokeId.FromString(@"invoke");

	private readonly SchedulerClock _clock = new();

	private readonly SuspendSignal _host = new();

	private readonly LogRecorder<StateMachineTree> _recorder = new();

	private StateMachineTreeCollection _trees = null!;

	[TestMethod]
	public async Task EventThatReachedItsQueue_StartsTheIdleTimeAnew()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		_clock.Advance(TimeSpan.FromMinutes(4));

		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();

		_clock.Advance(TimeSpan.FromMinutes(4));

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.FromMinutes(1));

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task IdleTimerThatFiresTooEarly_WaitsForTheRestOfTheIdleTimeOnly()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		_clock.Advance(TimeSpan.FromMinutes(2));
		tree.NoteActivity();

		// The timer that was started first fires: three minutes passed since the last change, two are left.
		_clock.Advance(TimeSpan.FromMinutes(3));

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.AreEqual(expected: 1, _clock.PendingTimers);

		_clock.Advance(TimeSpan.FromSeconds(119));

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.FromSeconds(1));

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task NoIdleTimeoutOption_TreeNeverSuspendsItselfAndStartsNoTimer()
	{
		var trees = new StateMachineTreeCollection
					{
						StateMachineTreeFactory = root => new ValueTask<StateMachineTree>(
													  new StateMachineTree(root) { SuspendOnIdleTimeout = null, TimeProvider = _clock, Logger = _recorder, HostSuspendSignal = _host })
					};

		var tree = await trees.Enter(Root);
		Admit(tree, Root, new Readiness(ready: true), static () => default);
		tree.NoteActivity();
		_clock.Advance(TimeSpan.FromDays(1));

		Assert.AreEqual(Timeout.InfiniteTimeSpan, tree.IdleTimeout);
		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.AreEqual(expected: 0, _clock.CreatedTimers);
	}

	[TestMethod]
	public async Task InfiniteIdleTime_StartsNoTimerWhateverHappens()
	{
		var tree = await Join(Timeout.InfiniteTimeSpan, Root, new Readiness(ready: true));

		tree.NoteActivity();
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();
		tree.InvokeStarted(Root, Invoke, new Readiness(ready: true));
		tree.InvokeEnded(Root, Invoke);

		Assert.AreEqual(expected: 0, _clock.CreatedTimers);
	}

	[TestMethod]
	public async Task TreeSuspendedForIdleness_TellsThatItClosedItselfAndWhichMachinesWereSuspended()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));
		await Join(TimeSpan.Zero, Child, new Readiness(ready: true), Root);
		await Join(TimeSpan.Zero, Other, new Readiness(ready: true), Root);

		Assert.IsFalse(tree.ClosedForIdleness);

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.IsTrue(tree.ClosedForIdleness);

		// One invoked machine ends instead of being suspended: it is not among the suspended ones.
		await _trees.LeaveEnded(Other, NotTold);
		await _trees.LeaveSuspended(Child, NotTold);

		StateMachineTree? endedTree = null;
		IReadOnlyList<SessionId>? suspended = null;

		await _trees.LeaveSuspended(
			Root, ended =>
				  {
					  endedTree = ended;
					  suspended = ended.SuspendedSessions;

					  return default;
				  });

		Assert.AreSame(tree, endedTree);
		CollectionAssert.AreEquivalent(new[] { Root, Child }, suspended!.ToArray());
		Assert.IsTrue(tree.ClosedForIdleness);
	}

	[TestMethod]
	public async Task TreeToldToSuspend_DidNotCloseItselfForIdleness()
	{
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true));

		tree.RequestSuspend();
		_clock.Advance(TimeSpan.FromMinutes(1));

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.IsFalse(tree.ClosedForIdleness);

		await _trees.LeaveSuspended(Root, NotTold);

		Assert.IsFalse(tree.ClosedForIdleness);
		CollectionAssert.AreEqual(new[] { Root }, tree.SuspendedSessions.ToArray());
	}

	[TestMethod]
	public async Task HostSuspended_TreeIsToldAndDidNotCloseItselfForIdleness()
	{
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true));

		_host.Suspend();

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.IsFalse(tree.ClosedForIdleness);

		// Ready or not: every event is let in until the machines left.
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();
	}

	[TestMethod]
	public async Task TreeToldToSuspendWhileItSettles_AndNothingElseHappened_ClosesAsIdle()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		_host.Suspend();

		Assert.IsTrue(tree.IsSuspendRequested);

		handOver.SetResult();

		// Its delayed events are given away and no machine got work: it had nothing to do, whoever told it to suspend.
		Assert.IsTrue(tree.ClosedForIdleness);
		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: true));
		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: false));
	}

	[TestMethod]
	public async Task TreeToldToSuspendWhileItSettles_AndAnEventCameMeanwhile_IsSuspendedWithWork()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: true));
		tree.EventQueued();
		tree.RequestSuspend();
		handOver.SetResult();

		// The tree is suspended, but not for having nothing to do: every event is let in, the machines keep them.
		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.IsFalse(tree.ClosedForIdleness);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();
	}

	[TestMethod]
	public async Task InvokedMachineThatEndsWhileTheTreeSettles_KeepsTheTreeUntilItsNextIdleTime()
	{
		var handOver = new TaskCompletionSource();
		var handOvers = 0;

		var tree = await Join(
			TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () =>
																	   {
																		   handOvers++;

																		   return new ValueTask(handOver.Task);
																	   });

		await Join(TimeSpan.Zero, Child, new Readiness(ready: true), Root);

		_clock.Advance(TimeSpan.Zero);

		Assert.AreEqual(expected: 1, handOvers);

		await _trees.LeaveEnded(Child, NotTold);
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();
		Assert.AreEqual(expected: 1, _recorder.Records.Count(static record => record.EventId == SuspendGivenUpEventId));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.AreEqual(expected: 2, handOvers);
	}

	[TestMethod]
	[DataRow(true, DisplayName = "invoke started")]
	[DataRow(false, DisplayName = "invoke ended")]
	public async Task InvokeThatStartsOrEndsWhileTheTreeSettles_KeepsTheTreeUntilItsNextIdleTime(bool started)
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		if (!started)
		{
			tree.InvokeStarted(Root, Invoke, new Readiness(ready: true));
		}

		_clock.Advance(TimeSpan.FromMinutes(1));

		// Stage one began: an event from outside is refused.
		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: false));

		if (started)
		{
			tree.InvokeStarted(Root, Invoke, new Readiness(ready: true));
		}
		else
		{
			tree.InvokeEnded(Root, Invoke);
		}

		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();

		_clock.Advance(TimeSpan.FromSeconds(59));

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.FromSeconds(1));

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task IdleTimeThatIsUpAgainWhileTheTreeSettles_DoesNotBeginASecondSuspend()
	{
		var handOver = new TaskCompletionSource();
		var handOvers = 0;

		var tree = await Join(
			TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () =>
																	   {
																		   handOvers++;

																		   return new ValueTask(handOver.Task);
																	   });

		_clock.Advance(TimeSpan.Zero);
		tree.NoteActivity();
		_clock.Advance(TimeSpan.Zero);

		Assert.AreEqual(expected: 1, handOvers);
		Assert.IsFalse(tree.IsSuspendRequested);

		// Stage one is still under way: only an event of a state machine is let in.
		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: false));

		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.AreEqual(expected: 2, handOvers);
	}

	[TestMethod]
	public async Task SuspendGivenUp_IsRecordedOnceAtDebugWithTheRoot()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		tree.NoteActivity();
		handOver.SetResult();

		var record = _recorder.Records.Single();

		Assert.AreEqual(Level.Debug, record.Level);
		Assert.AreEqual(SuspendGivenUpEventId, record.EventId);
		Assert.Contains(substring: "root", record.Message ?? "");
	}

	[TestMethod]
	public async Task DueEventForAMachineThatIsNotBuiltYet_IsRefused()
	{
		var tree = await Trees(TimeSpan.FromMinutes(1)).Enter(Root);

		tree.Join(Root, new HandingOverScheduler(static () => default));

		Assert.ThrowsExactly<EventRefusedException>(() => { _ = tree.ReturnDueEvent(Root, scheduledEvent: null!, CancellationToken.None); });
	}

	[TestMethod]
	public async Task DueEventForASessionThatIsNotInTheTree_IsRefused()
	{
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true));

		Assert.ThrowsExactly<EventRefusedException>(() => { _ = tree.ReturnDueEvent(Child, scheduledEvent: null!, CancellationToken.None); });
	}

	[TestMethod]
	public async Task DueEventForAMachineThatLeftTheMemory_IsRefused()
	{
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true));
		await Join(TimeSpan.FromMinutes(1), Child, new Readiness(ready: true), Root);

		tree.RequestSuspend();
		await _trees.LeaveSuspended(Child, NotTold);

		Assert.ThrowsExactly<EventRefusedException>(() => { _ = tree.ReturnDueEvent(Child, scheduledEvent: null!, CancellationToken.None); });
	}

	[TestMethod]
	public async Task HandOverOfOneMachine_AsksOnlyTheSchedulerOfThatMachine()
	{
		List<string> handedOver = [];
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true), handOver: () => HandOver("root"));
		await Join(TimeSpan.FromMinutes(1), Child, new Readiness(ready: true), Root, () => HandOver("child"));

		await tree.HandOverDelayedEvents(Child);

		CollectionAssert.AreEqual(new[] { "child" }, handedOver);

		// A session that is not in the tree has nothing to hand over.
		await tree.HandOverDelayedEvents(Other);

		CollectionAssert.AreEqual(new[] { "child" }, handedOver);

		return;

		ValueTask HandOver(string machine)
		{
			handedOver.Add(machine);

			return default;
		}
	}

	[TestMethod]
	public async Task SessionOfTheTree_IsKnownWhileItsMachineIsInMemoryOrSuspendedAndNotAfterItEnded()
	{
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true));
		await Join(TimeSpan.FromMinutes(1), Child, new Readiness(ready: true), Root);
		await Join(TimeSpan.FromMinutes(1), Other, new Readiness(ready: true), Root);

		Assert.IsTrue(tree.Contains(Child));

		await _trees.LeaveSuspended(Child, NotTold);
		await _trees.LeaveEnded(Other, NotTold);

		Assert.IsTrue(tree.Contains(Root));
		Assert.IsTrue(tree.Contains(Child));
		Assert.IsFalse(tree.Contains(Other));
		Assert.IsFalse(tree.Ended.IsCompleted);
	}

	[TestMethod]
	public async Task LastMachineLeft_NothingJoinsTheTreeAnyMore()
	{
		var tree = await Join(TimeSpan.FromMinutes(1), Root, new Readiness(ready: true));

		await _trees.LeaveSuspended(Root, NotTold);

		Assert.IsTrue(tree.Ended.IsCompleted);
		Assert.IsFalse(tree.TryEnter(Child));
		Assert.IsFalse(tree.Contains(Child));
	}

	/// <summary>
	///     Events are let in and queued from several threads while the idle time of the tree is up again and again. Whatever
	///     the order: the tree never closes itself while an event that it let in is not in its queue, and once everything is
	///     queued it does close.
	/// </summary>
	[TestMethod]
	[Timeout(60_000)]
	public async Task EventsLetInFromManyThreadsWhileTheIdleTimeIsUp_TreeNeverClosesWithAnEventOnItsWay()
	{
		const int rounds = 40;
		const int threads = 4;
		const int eventsPerThread = 500;

		var closedWithEventOnItsWay = 0;

		for (var round = 0; round < rounds; round++)
		{
			var clock = new SchedulerClock();
			var trees = NewTrees(TimeSpan.Zero, clock, new SuspendSignal(), Mock.Of<ILogger<StateMachineTree>>());
			var tree = await trees.Enter(Root);
			Admit(tree, Root, new Readiness(ready: true), static () => default);

			var done = 0;

			var idleTime = Task.Run(() =>
									{
										while (Volatile.Read(ref done) == 0)
										{
											clock.Advance(TimeSpan.Zero);

											// Without it this loop takes the whole time slice of a processor from the senders on a busy machine.
											Thread.Yield();
										}
									});

			var senders = Enumerable.Range(start: 0, threads)
									.Select(thread => Task.Run(() =>
															   {
																   for (var i = 0; i < eventsPerThread; i++)
																   {
																	   if (!tree.TryAdmitEvent(fromStateMachine: (i + thread) % 2 == 0))
																	   {
																		   continue;
																	   }

																	   if (tree.ClosedForIdleness)
																	   {
																		   Interlocked.Increment(ref closedWithEventOnItsWay);
																	   }

																	   Thread.Yield();

																	   if (tree.ClosedForIdleness)
																	   {
																		   Interlocked.Increment(ref closedWithEventOnItsWay);
																	   }

																	   tree.EventQueued();
																   }
															   }))
									.ToArray();

			await Task.WhenAll(senders);
			Volatile.Write(ref done, value: 1);
			await idleTime;

			// Everything that was let in is queued: the next idle time suspends the tree, if it is not suspended yet.
			tree.NoteActivity();
			clock.Advance(TimeSpan.Zero);

			Assert.IsTrue(tree.IsSuspendRequested);
			Assert.IsTrue(tree.ClosedForIdleness);
			Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: true));
		}

		Assert.AreEqual(expected: 0, closedWithEventOnItsWay);
	}

	private static ValueTask NotTold(StateMachineTree endedTree) => default;

	private async Task<StateMachineTree> Join(TimeSpan idleTimeout,
											  SessionId sessionId,
											  ISuspendReadiness machine,
											  SessionId? parentSessionId = null,
											  Func<ValueTask>? handOver = null)
	{
		var tree = await Trees(idleTimeout).Enter(sessionId, parentSessionId);

		Admit(tree, sessionId, machine, handOver ?? (static () => default));

		return tree;
	}

	/// <summary>The machine of the session is built, with its readiness and a scheduler whose hand-over is given.</summary>
	private static void Admit(StateMachineTree tree,
							  SessionId sessionId,
							  ISuspendReadiness machine,
							  Func<ValueTask> handOver)
	{
		tree.Join(sessionId, machine);
		tree.Join(sessionId, new HandingOverScheduler(handOver));
		tree.MachineBuilt(sessionId);
	}

	private StateMachineTreeCollection Trees(TimeSpan idleTimeout) => _trees ??= NewTrees(idleTimeout, _clock, _host, _recorder);

	private static StateMachineTreeCollection NewTrees(TimeSpan idleTimeout,
													   TimeProvider timeProvider,
													   SuspendSignal hostSignal,
													   ILogger<StateMachineTree> logger)
	{
		var suspendOnIdleTimeout = Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == idleTimeout);

		return new StateMachineTreeCollection
			   {
				   StateMachineTreeFactory = root => new ValueTask<StateMachineTree>(
												 new StateMachineTree(root)
												 {
													 SuspendOnIdleTimeout = suspendOnIdleTimeout, TimeProvider = timeProvider, Logger = logger, HostSuspendSignal = hostSignal
												 })
			   };
	}

	private sealed class Readiness(bool ready) : ISuspendReadiness
	{
	#region Interface ISuspendReadiness

		public bool CanSuspend() => ready;

	#endregion
	}

	/// <summary>The delayed events of a machine: nothing is due, and the hand-over does what the test gives.</summary>
	private sealed class HandingOverScheduler : OnDemandEventScheduler
	{
		private readonly Func<ValueTask> _handOver;

		// The scheduler is only asked by the tree here: it needs none of what the container gives it.
#pragma warning disable CS8618
		[SetsRequiredMembers]
		public HandingOverScheduler(Func<ValueTask> handOver) => _handOver = handOver;
#pragma warning restore CS8618

		public override bool CanSuspend() => true;

		public override ValueTask HandOver() => _handOver();
	}
}
