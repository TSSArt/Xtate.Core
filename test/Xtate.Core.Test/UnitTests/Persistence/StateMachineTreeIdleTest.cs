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

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>When a tree of state machines suspends itself for having nothing to do, and what it lets in meanwhile.</summary>
[TestClass]
public class StateMachineTreeIdleTest
{
	private const int MachineCannotAnswerEventId = 15701;

	private const int HandOverFailedEventId = 15702;

	private static readonly SessionId Root = SessionId.FromString(@"root");

	private static readonly SessionId Child = SessionId.FromString(@"child");

	private static readonly InvokeId Invoke = InvokeId.FromString(@"invoke");

	private readonly SchedulerClock _clock = new();

	private readonly LogRecorder<StateMachineTree> _recorder = new();

	private StateMachineTreeCollection _trees = null!;

	private ILogger<StateMachineTree> _logger => _recorder;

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

		tree.NoteActivity();
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task MachineThatIsNotBuiltYet_KeepsTheTree()
	{
		var tree = await Trees(TimeSpan.Zero).Enter(Root);

		tree.NoteActivity();
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.CanSuspend(Root));
		Assert.IsFalse(tree.IsSuspendRequested);

		Admit(tree, Root, new Readiness(ready: true), static () => default);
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

		await _trees.LeaveEnded(Child, static _ => default);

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
		tree.NoteActivity();
		_clock.Advance(TimeSpan.FromMinutes(4));

		Assert.IsFalse(tree.IsSuspendRequested);

		_clock.Advance(TimeSpan.FromMinutes(1));

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task StageOne_DelayedEventsOfEveryMachineAreGivenAway()
	{
		List<SessionId> handedOver = [];
		var tree = await Trees(TimeSpan.Zero).Enter(Root);
		await _trees.Enter(Child, Root);

		Admit(tree, Root, new Readiness(ready: true), () => HandOver(Root));
		Admit(tree, Child, new Readiness(ready: true), () => HandOver(Child));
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

		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();

		// Stage one lasts until the delayed events are given away.
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: false));
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: true));
		tree.EventQueued();

		handOver.SetResult();

		// Something happened in the tree since stage one began: it is not suspended, and every event is let in again.
		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();
	}

	[TestMethod]
	public async Task TreeThatDidNotSettle_IsSuspendedAfterItsNextIdleTime()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		tree.NoteActivity();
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
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
	}

	[TestMethod]
	public async Task EventThatIsNotInTheQueueYet_KeepsTheTree()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);

		tree.EventQueued();
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task TreeThatIsBeingSuspended_LetsNoEventIn()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: false));
		Assert.IsFalse(tree.TryAdmitEvent(fromStateMachine: true));
	}

	[TestMethod]
	public async Task DelayedEventsThatAreNotTakenOver_TreeWorksOnAndTriesAgainAfterSomethingHappened()
	{
		var refuses = true;
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => refuses ? throw new InvalidOperationException("refused") : default(ValueTask));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
		tree.EventQueued();

		refuses = false;
		_clock.Advance(TimeSpan.Zero);

		Assert.IsTrue(tree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task DelayedEventsThatAreNotTakenOver_AreLoggedOnceAsAWarningWithTheRoot()
	{
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: static () => throw new InvalidOperationException("refused"));

		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);

		var record = _recorder.Records.Single(r => r.Level is Level.Warning or Level.Error);
		Assert.AreEqual(Level.Warning, record.Level);
		Assert.AreEqual(HandOverFailedEventId, record.EventId);
		Assert.Contains(Root.Value, record.Message!);
		Assert.IsInstanceOfType<InvalidOperationException>(record.Entity);
	}

	[TestMethod]
	public async Task MachineThatCannotTellWhetherItCanBeSuspended_IsLoggedOnceAsAnErrorAndTheTreeStays()
	{
		var tree = await Join(TimeSpan.Zero, Root, new ThrowingReadiness());

		_clock.Advance(TimeSpan.Zero);

		Assert.IsFalse(tree.IsSuspendRequested);

		var record = _recorder.Records.Single(r => r.Level is Level.Warning or Level.Error);
		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(MachineCannotAnswerEventId, record.EventId);
		Assert.Contains(Root.Value, record.Message!);
		Assert.IsInstanceOfType<InvalidOperationException>(record.Entity);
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
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
	}

	[TestMethod]
	public async Task MachineThatJoinsWhileTheTreeSettles_KeepsTheTree()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));

		_clock.Advance(TimeSpan.Zero);
		await _trees.Enter(Child, Root);
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
	}

	[TestMethod]
	public async Task MachineBuiltWhileTheTreeSettles_KeepsTheTree()
	{
		var handOver = new TaskCompletionSource();
		var tree = await Join(TimeSpan.Zero, Root, new Readiness(ready: true), handOver: () => new ValueTask(handOver.Task));
		await _trees.Enter(Child, Root);

		_clock.Advance(TimeSpan.Zero);
		Admit(tree, Child, new Readiness(ready: true), static () => default);
		handOver.SetResult();

		Assert.IsFalse(tree.IsSuspendRequested);
		Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
	}

	[TestMethod]
	public async Task TreeThatEnded_LeavesNoIdleTimerAndStartsNone()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		Assert.AreEqual(expected: 1, _clock.PendingTimers);

		await _trees.LeaveSuspended(Root, static _ => default);

		Assert.AreEqual(expected: 0, _clock.PendingTimers);

		tree.NoteActivity();

		Assert.AreEqual(expected: 0, _clock.PendingTimers);
	}

	[TestMethod]
	public async Task ManyChanges_OneIdleTimer()
	{
		var tree = await Join(TimeSpan.FromMinutes(5), Root, new Readiness(ready: true));

		for (var i = 0; i < 100; i++)
		{
			tree.NoteActivity();
			Assert.IsTrue(tree.TryAdmitEvent(fromStateMachine: false));
			tree.EventQueued();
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
		tree.NoteActivity();
		_clock.Advance(TimeSpan.FromMinutes(5) - halfMillisecond);

		Assert.IsTrue(tree.IsSuspendRequested);
		Assert.AreEqual(expected: 0, _clock.PendingTimers);
	}

	[TestMethod]
	[Timeout(60_000)]
	public async Task ChangesFromManyThreads_TreeIsSuspendedAfterTheLastOne()
	{
		var trees = NewTrees(TimeSpan.FromMilliseconds(20), TimeProvider.System);
		var tree = await trees.Enter(Root);
		var suspended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var registration = tree.SuspendSignal.Register(() => suspended.TrySetResult());
		Admit(tree, Root, new Readiness(ready: true), static () => default);

		Parallel.For(
			fromInclusive: 0, toExclusive: 8, _ =>
											  {
												  for (var i = 0; i < 10_000; i++)
												  {
													  tree.NoteActivity();

													  // The tree may be suspended already, if this thread was held up for its idle time.
													  if (tree.TryAdmitEvent(fromStateMachine: false))
													  {
														  tree.EventQueued();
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

	private StateMachineTreeCollection Trees(TimeSpan idleTimeout) => _trees ??= NewTrees(idleTimeout, _clock, _logger);

	private static StateMachineTreeCollection NewTrees(TimeSpan idleTimeout, TimeProvider timeProvider, ILogger<StateMachineTree>? logger = null)
	{
		var suspendOnIdleTimeout = Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == idleTimeout);
		var hostSignal = new SuspendSignal();

		return new StateMachineTreeCollection
			   {
				   StateMachineTreeFactory = root => new ValueTask<StateMachineTree>(
												 new StateMachineTree(root)
												 {
													 SuspendOnIdleTimeout = suspendOnIdleTimeout, TimeProvider = timeProvider, Logger = logger ?? Mock.Of<ILogger<StateMachineTree>>(),
													 HostSuspendSignal = hostSignal
												 })
			   };
	}

	private sealed class ThrowingReadiness : ISuspendReadiness
	{
	#region Interface ISuspendReadiness

		public bool CanSuspend() => throw new InvalidOperationException("The machine cannot answer.");

	#endregion
	}

	private sealed class Readiness(bool ready) : ISuspendReadiness
	{
		public bool Ready { get; set; } = ready;

	#region Interface ISuspendReadiness

		public bool CanSuspend() => Ready;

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
