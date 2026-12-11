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
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>When a tree of state machines suspends itself for having nothing to do, and what it lets in meanwhile.</summary>
[TestClass]
public class StateMachineTreeIdleTest
{
	private static readonly SessionId Root = SessionId.FromString(@"root");

	private static readonly SessionId Child = SessionId.FromString(@"child");

	private static readonly InvokeId Invoke = InvokeId.FromString(@"invoke");

	private readonly SchedulerClock _clock = new();

	private StateMachineTrees _trees = null!;

	[TestMethod]
	public async Task MachineHasNothingToDo_TreeIsSuspendedWhenItsIdleTimeIsUp()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task MachineThatHasWork_KeepsTheTree()
	{
		var machine = new Readiness(ready: false);
		var tree = await Join(TimeSpan.Zero, Root, machine);

		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);

		// Nothing is tried again before something happened in the tree.
		machine.Ready = true;
		_clock.Advance(TimeSpan.FromDays(1));

		Assert.IsFalse(tree.IsSuspendRequested);

		tree.Changed();
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task MachineThatIsNotBuiltYet_KeepsTheTree()
	{
		var tree = await Trees(TimeSpan.Zero).Join(Root);

		tree.Changed();
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.CanSuspend(Root));
		Assert.IsFalse(tree.IsSuspendRequested);

		tree.Admit(Root, new Readiness(ready: true), static () => default);
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task MachineIsAskedForWhatItInvokes()
	{
		var invoke = new Readiness(ready: false);
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		tree.InvokeStarted(Root, Invoke, invoke);

		Assert.IsFalse(tree.CanSuspend(Root));

		invoke.Ready = true;

		Assert.IsTrue(tree.CanSuspend(Root));

		invoke.Ready = false;
		tree.InvokeEnded(Root, Invoke);

		Assert.IsTrue(tree.CanSuspend(Root));
	}

	[TestMethod]
	public async Task InvokeThatRuns_KeepsTheTreeUntilItEnded()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		tree.InvokeStarted(Root, Invoke, new Readiness(ready: false));
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);

		tree.InvokeEnded(Root, Invoke);
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task MachineThatIsNotInMemory_CannotBeSuspended()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		Assert.IsFalse(tree.CanSuspend(Child));

		await Join(TimeSpan.Zero, Child, new Readiness(ready: true), Root);

		Assert.IsTrue(tree.CanSuspend(Child));

		await _trees.Leave(Child, suspended: false, static _ => default);

		Assert.IsFalse(tree.CanSuspend(Child));
	}

	[TestMethod]
	public async Task InfiniteIdleTime_TreeIsNeverSuspendedForHavingNothingToDo()
	{
		var tree = await Join(Timeout.InfiniteTimeSpan, Root, new Readiness(ready: true));

		_clock.Advance(TimeSpan.FromDays(1));

		Assert.IsFalse(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task IdleTime_StartsAnewWithEverythingThatHappensInTheTree()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		_clock.Advance(TimeSpan.FromMinutes(4));
		tree.Changed();
		_clock.Advance(TimeSpan.FromMinutes(4));

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.FromMinutes(1));

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task StageOne_DelayedEventsOfEveryMachineAreGivenAway()
	{
		List<SessionId> handedOver = [];
		var tree = await Trees(TimeSpan.Zero).Join(Root);
		await _trees.Join(Child, Root);

		tree.Admit(Root, new Readiness(ready: true), () => HandOver(Root));
		tree.Admit(Child, new Readiness(ready: true), () => HandOver(Child));
		_clock.Advance(TimeSpan.Zero);

		CollectionAssert.AreEquivalent(new[] { Root, Child }, handedOver);
		Assert.IsTrue(tree.IsSuspendRequested);

		return;

		ValueTask HandOver(SessionId machine)
		{
			handedOver.Add(machine);

			return default;
		}
	}

	[TestMethod]
	public async Task StageOne_OnlyAnEventOfAStateMachineIsLetIn_AndTheTreeWorksOnAfterIt()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
		tree.EventArrived();

		// Stage one lasts until the delayed events are given away.
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.EventArrives(fromStateMachine: false));
		Assert.IsTrue(tree.EventArrives(fromStateMachine: true));
		tree.EventArrived();

		handOver.SetResult();

		// Something happened in the tree since stage one began: it is not suspended, and every event is let in again.
		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
		tree.EventArrived();
	}

	[TestMethod]
	public async Task TreeThatDidNotSettle_IsSuspendedAfterItsNextIdleTime()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		tree.Changed();
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task StageTwo_MachineThatGotWorkMeanwhile_KeepsTheTree()
	{
		var machine = new Readiness(ready: true);
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, machine, handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		machine.Ready = false;
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
	}

	[TestMethod]
	public async Task EventThatIsNotInTheQueueYet_KeepsTheTree()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);

		tree.EventArrived();
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task TreeThatIsBeingSuspended_LetsNoEventIn()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.IsFalse(tree.EventArrives(fromStateMachine: false));
		Assert.IsFalse(tree.EventArrives(fromStateMachine: true));
	}

	[TestMethod]
	public async Task DelayedEventsThatAreNotTakenOver_TreeWorksOnAndTriesAgainAfterSomethingHappened()
	{
		var refuses = true;
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => refuses ? throw new InvalidOperationException("refused") : default(ValueTask));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
		tree.EventArrived();

		refuses = false;
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task TreeToldToSuspend_DoesNotSettle()
	{
		var handedOver = 0;
		var tree = await Join(
			TimeSpan.FromMinutes(1), Root, new Readiness(ready: true), handOver: () =>
																				 {
																					 handedOver++;

																					 return default;
																				 });

		tree.RequestSuspend();
		_clock.Advance(TimeSpan.FromMinutes(1));

		// Every event is still let in: the machines are suspended ready or not, as before.
		Assert.AreEqual(expected: 0, handedOver);
		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
	}

	[TestMethod]
	public async Task MachineThatJoinsWhileTheTreeSettles_KeepsTheTree()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		await _trees.Join(Child, Root);
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
	}

	[TestMethod]
	public async Task MachineBuiltWhileTheTreeSettles_KeepsTheTree()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));
		await _trees.Join(Child, Root);

		_clock.Advance(TimeSpan.Zero);
		tree.Admit(Child, new Readiness(ready: true), static () => default);
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
	}

	[TestMethod]
	public async Task TreeThatEnded_LeavesNoIdleTimerAndStartsNone()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		Assert.AreEqual(expected: 1, _clock.PendingTimers);

		await _trees.Leave(Root, suspended: true, static _ => default);

		Assert.AreEqual(expected: 0, _clock.PendingTimers);

		tree.Changed();

		Assert.AreEqual(expected: 0, _clock.PendingTimers);
	}

	[TestMethod]
	public async Task ManyChanges_OneIdleTimer()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		for (var i = 0; i < 100; i++)
		{
			tree.Changed();
			Assert.IsTrue(tree.EventArrives(fromStateMachine: false));
			tree.EventArrived();
		}

		Assert.AreEqual(expected: 1, _clock.CreatedTimers);
	}

	[TestMethod]
	public async Task RestOfIdleTimeUnderOneMillisecond_CountsAsUp()
	{
		// Half a millisecond, in ticks: FromMilliseconds rounds to whole milliseconds on .NET Framework.
		var halfMillisecond = TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2);
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		_clock.Advance(halfMillisecond);
		tree.Changed();
		_clock.Advance(TimeSpan.FromMinutes(5) - halfMillisecond);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.AreEqual(expected: 0, _clock.PendingTimers);
	}

	[TestMethod]
	[Timeout(60_000)]
	public async Task ChangesFromManyThreads_TreeIsSuspendedAfterTheLastOne()
	{
		var trees = NewTrees(TimeSpan.FromMilliseconds(20), TimeProvider.System);
		var tree = await trees.Join(Root);
		var suspended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		tree.SuspendEventDispatcher.OnSuspend += () => suspended.TrySetResult();
		tree.Admit(Root, new Readiness(ready: true), static () => default);

		Parallel.For(
			fromInclusive: 0, toExclusive: 8, _ =>
											  {
												  for (var i = 0; i < 10_000; i++)
												  {
													  tree.Changed();

													  // The tree may be suspended already, if this thread was held up for its idle time.
													  if (tree.EventArrives(fromStateMachine: false))
													  {
														  tree.EventArrived();
													  }
												  }
											  });

		// Whichever change was the last, the idle timer runs after it: the tree is not left in memory.
		await suspended.Task;
	}

	private async Task<StateMachineTree> Join(TimeSpan idleTimeout,
											  SessionId sessionId,
											  ISuspendReadiness machine,
											  SessionId? parentSessionId = null,
											  Func<ValueTask>? handOver = null)
	{
		var tree = await Trees(idleTimeout).Join(sessionId, parentSessionId);

		tree.Admit(sessionId, machine, handOver ?? (static () => default));

		return tree;
	}

	private StateMachineTrees Trees(TimeSpan idleTimeout) => _trees ??= NewTrees(idleTimeout, _clock);

	private static StateMachineTrees NewTrees(TimeSpan idleTimeout, TimeProvider timeProvider)
	{
		var suspendOnIdleTimeout = Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == idleTimeout);

		return new StateMachineTrees
			   {
				   HostSuspendEventDispatcher = new SuspendEventDispatcher(),
				   StateMachineTreeFactory = root => new ValueTask<StateMachineTree>(new StateMachineTree(root) { SuspendOnIdleTimeout = suspendOnIdleTimeout, TimeProvider = timeProvider })
			   };
	}

	private sealed class Readiness(bool ready) : ISuspendReadiness
	{
		public bool Ready { get; set; } = ready;

	#region Interface ISuspendReadiness

		public bool CanSuspend() => Ready;

	#endregion
	}
}
