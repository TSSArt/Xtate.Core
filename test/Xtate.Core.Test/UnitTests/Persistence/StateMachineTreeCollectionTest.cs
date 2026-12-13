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
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class StateMachineTreeCollectionTest
{
	private static readonly SessionId Root = SessionId.FromString(@"root");

	private static readonly SessionId Child = SessionId.FromString(@"child");

	private static readonly SessionId Other = SessionId.FromString(@"other");

	private readonly SuspendSignal _host = new();

	private StateMachineTreeCollection _trees = null!;

	[TestInitialize]
	public void Initialize() =>
		_trees = new StateMachineTreeCollection
				 {
					 StateMachineTreeFactory = root => new ValueTask<StateMachineTree>(new StateMachineTree(root) { SuspendOnIdleTimeout = null, TimeProvider = TimeProvider.System, Logger = Mock.Of<ILogger<StateMachineTree>>(), HostSuspendSignal = _host })
				 };

	[TestMethod]
	public async Task InvokedMachine_JoinsTheTreeOfTheMachineThatInvokesIt()
	{
		var rootTree = await _trees.Enter(Root, parentSessionId: null);
		var childTree = await _trees.Enter(Child, Root);

		Assert.AreSame(rootTree, childTree);
		Assert.AreSame(_trees.Get(Root).SuspendSignal, _trees.Get(Child).SuspendSignal);
	}

	[TestMethod]
	public async Task MachineNobodyInvoked_IsTheRootOfANewTree()
	{
		var rootTree = await _trees.Enter(Root, parentSessionId: null);
		var otherTree = await _trees.Enter(Other, parentSessionId: null);

		Assert.AreNotSame(rootTree, otherTree);
	}

	[TestMethod]
	public async Task InvokedMachineWhoseInvokerIsInNoTree_IsRefused()
	{
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _trees.Enter(Child, Root).AsTask());

		Assert.IsNull(_trees.Find(Child));
	}

	[TestMethod]
	public void SessionInNoTree_GetsNoSuspendSignal()
	{
		var getter = new StateMachineTreeGetter
					 {
						 StateMachineSessionId = Mock.Of<IStateMachineSessionId>(id => id.SessionId == Other),
						 StateMachineTreeCollection = _trees
					 };

		// Not the one of the host: a tree that is suspended alone would not suspend the machine.
		Assert.Throws<Exception>(() => getter.GetSuspendSignal());
	}

	[TestMethod]
	public void SuspendOfSessionInNoTree_HasNothingToWaitFor() => Assert.IsTrue(_trees.SuspendTree(Other).IsCompletedSuccessfully);

	[TestMethod]
	public async Task SuspendOfOneTree_DoesNotTouchTheOther()
	{
		await _trees.Enter(Root, parentSessionId: null);
		await _trees.Enter(Other, parentSessionId: null);

		_ = _trees.SuspendTree(Root);

		Assert.IsTrue(_trees.Get(Root).IsSuspendRequested);
		Assert.IsFalse(_trees.Get(Other).IsSuspendRequested);
		Assert.IsFalse(_host.IsSuspendRequested);
	}

	[TestMethod]
	public async Task Suspend_WaitsUntilTheLastMachineOfTheTreeLeft()
	{
		await _trees.Enter(Root, parentSessionId: null);
		await _trees.Enter(Child, Root);

		var suspend = _trees.SuspendTree(Child).AsTask();

		await _trees.LeaveSuspended(Root, NotTold);

		Assert.IsFalse(suspend.IsCompleted);

		// The root left already: asked by its session, the tree is still the one that is being suspended.
		var secondSuspend = _trees.SuspendTree(Root).AsTask();

		Assert.IsFalse(secondSuspend.IsCompleted);

		await _trees.LeaveSuspended(Child, NotTold);

		await suspend;
		await secondSuspend;

		Assert.IsNull(_trees.Find(Root));
	}

	[TestMethod]
	public async Task SessionWhosePreviousStayIsNotOver_JoinsAfterItsTreeEnded()
	{
		var previousTree = await _trees.Enter(Root, parentSessionId: null);
		await _trees.Enter(Child, Root);
		await _trees.LeaveSuspended(Root, NotTold);

		var join = _trees.Enter(Root, parentSessionId: null).AsTask();

		Assert.IsFalse(join.IsCompleted);

		var told = new TaskCompletionSource();
		StateMachineTree? endedTree = null;

		var leave = _trees.LeaveSuspended(
							  Child, ended =>
													  {
														  endedTree = ended;

														  return new ValueTask(told.Task);
													  })
						  .AsTask();

		// The tree ended, but its end is not told yet: the session stays taken.
		Assert.AreSame(previousTree, endedTree);
		Assert.IsFalse(join.IsCompleted);
		Assert.AreSame(previousTree, _trees.Find(Root));

		told.SetResult();
		await leave;

		var tree = await join;

		Assert.AreNotSame(previousTree, tree);
		Assert.IsFalse(tree.SuspendSignal.IsSuspendRequested);
	}

	[TestMethod]
	public async Task EndOfTreeThatCouldNotBeTold_FreesItsSessionsAllTheSame()
	{
		var previousTree = await _trees.Enter(Root, parentSessionId: null);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _trees.LeaveSuspended(
																				   Root, static _ => throw new InvalidOperationException("The service cannot be reached."))
																			   .AsTask());

		// Who could not tell the end learns it; the session is not taken for ever.
		Assert.IsTrue(previousTree.Ended.IsCompleted);
		Assert.IsNull(_trees.Find(Root));
		Assert.AreNotSame(previousTree, await _trees.Enter(Root, parentSessionId: null));
	}

	[TestMethod]
	public async Task SessionOfMachineThatEnded_IsForgottenAtOnce()
	{
		var tree = await _trees.Enter(Root, parentSessionId: null);
		await _trees.Enter(Child, Root);

		await _trees.LeaveEnded(Child, NotTold);

		Assert.IsNull(_trees.Find(Child));
		Assert.AreSame(tree, _trees.Find(Root));
		Assert.AreSame(tree, await _trees.Enter(Child, Root));
	}

	[TestMethod]
	[Timeout(60_000)]
	public async Task StaysOfOneSessionFromManyThreads_FollowOneAnotherAndLeaveNoSessionBehind()
	{
		var inStay = 0;

		await Task.WhenAll(Enumerable.Range(start: 0, count: 8).Select(thread => Task.Run(Stays)));

		Assert.IsNull(_trees.Find(Root));
		Assert.IsNull(_trees.Find(Child));

		return;

		async Task Stays()
		{
			for (var i = 0; i < 500; i++)
			{
				var tree = await _trees.Enter(Root, parentSessionId: null);

				// The session is in one tree at a time: the next stay begins when the previous tree ended.
				Assert.AreEqual(expected: 1, Interlocked.Increment(ref inStay));
				Assert.AreSame(tree, await _trees.Enter(Child, Root));

				StateMachineTree? endedTree = null;

				await _trees.LeaveSuspended(Child, Ended);
				Assert.IsNull(endedTree);
				Interlocked.Decrement(ref inStay);
				await (i % 2 == 0 ? _trees.LeaveSuspended(Root, Ended) : _trees.LeaveEnded(Root, Ended));

				Assert.AreSame(tree, endedTree);
				Assert.IsTrue(tree.Ended.IsCompleted);

				continue;

				ValueTask Ended(StateMachineTree ended)
				{
					// The end is not known before it is told.
					Assert.IsFalse(ended.Ended.IsCompleted);
					endedTree = ended;

					return default;
				}
			}
		}
	}

	[TestMethod]
	public async Task HostSuspended_EveryTreeIsToldAndNoNewTreeIsTaken()
	{
		var rootTree = await _trees.Enter(Root, parentSessionId: null);
		var calls = 0;
		using var registration = rootTree.SuspendSignal.Register(() => calls++);

		_host.Suspend();

		Assert.AreEqual(expected: 1, calls);
		Assert.IsTrue(rootTree.SuspendSignal.IsSuspendRequested);

		// A root that starts later is refused, and its session is free: the host has nothing it does not suspend.
		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => _trees.Enter(Other, parentSessionId: null).AsTask());

		Assert.IsNull(_trees.Find(Other));

		// A machine that a tree in memory invokes joins it, and is suspended with it.
		Assert.AreSame(rootTree, await _trees.Enter(Child, Root));
	}

	[TestMethod]
	public async Task HostSuspendedWhileATreeFailsToSuspend_EveryOtherTreeIsToldStill()
	{
		var failingTree = await _trees.Enter(Root, parentSessionId: null);
		var otherTree = await _trees.Enter(Other, parentSessionId: null);
		using var failing = failingTree.SuspendSignal.Register(static () => throw new InvalidOperationException());
		using var other = otherTree.SuspendSignal.Register(static () => { });

		Assert.ThrowsExactly<AggregateException>(_host.Suspend);

		Assert.IsTrue(failingTree.IsSuspendRequested);
		Assert.IsTrue(otherTree.IsSuspendRequested);
	}

	[TestMethod]
	public async Task HostSuspendedAfterATreeEnded_DoesNotTellIt()
	{
		var tree = await _trees.Enter(Root, parentSessionId: null);
		var calls = 0;
		using var registration = tree.SuspendSignal.Register(() => calls++);

		await _trees.LeaveEnded(Root, NotTold);

		_host.Suspend();

		Assert.AreEqual(expected: 0, calls);
	}

	[TestMethod]
	public async Task MachineBuiltInTreeThatIsNotSuspended_IsNotTold()
	{
		var tree = await _trees.Enter(Root, parentSessionId: null);
		var calls = 0;
		using var registration = tree.SuspendSignal.Register(() => calls++);

		tree.MachineBuilt(Root);

		Assert.AreEqual(expected: 0, calls);
	}

	private static ValueTask NotTold(StateMachineTree endedTree) => default;
}
