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
using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A tree of state machines is resumed, gets an event and is suspended, many times in one host. Nothing of a stay in
///     memory is kept after it: the host does not grow with the number of stays.
/// </summary>
[TestClass]
public class SuspendLeavesNothingInMemoryTest
{
	private const int Stays = 20;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
								     <state id="p">
								       <onentry><send event="late" delay="3600s" /></onentry>
								       <invoke id="c" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								             <state id="s">
								               <transition event="poke"><log label="poked" /></transition>
								             </state>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="ping"><send event="poke" target="#_c" /><send event="late" delay="3600s" /></transition>
								       <transition event="error"><log label="failed" /></transition>
								     </state>
								   </scxml>
								   """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task TreeResumedAndSuspendedManyTimes_NoStayIsKeptInMemory()
	{
		var sessionId = SessionId.FromString(@"suspend-leaves-nothing-in-memory");
		var labels = new Labels();
		var stays = new StaysInMemory();
		var clock = new SchedulerClock();

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(new StateMachinePersistenceTest.TestStorage());
																												 services.AddConstant(
																													 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel ==
																														 PersistenceLevel.StableState));
																												 services.AddConstant(
																													 Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
																												 services.AddConstant<TimeProvider>(clock);
																												 services.AddConstant<IStateMachineDirectory>(new NoSharedServices());
																												 services.AddConstant<ISuspendedEventScheduler>(new NoSharedServices());
																												 services.AddConstant<ILogController>(labels);
																												 services.AddConstant(stays);
																												 services.AddImplementation<InterpreterWitness>().For<INotifyStateChanged>();
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		await Stay(scopeManager, dispatcher, trees, stays, clock, labels, new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, poked: 0);

		for (var stay = 1; stay <= Stays; stay++)
		{
			await Stay(scopeManager, dispatcher, trees, stays, clock, labels, new ResumedStateMachine(sessionId), stay);
		}

		Assert.AreEqual(Stays, labels.Count(@"poked"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		// A machine and its child for every stay were seen; none of them, and none of their trees, is alive now.
		Assert.IsGreaterThanOrEqualTo(2 * (Stays + 1), stays.Seen);

		await stays.WaitUntilNoneIsAlive();

		await host.Stop();
	}

	/// <summary>One stay of the tree in memory. Its own method, so that nothing of the stay is held by the test.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static async Task Stay(IStateMachineScopeManager scopeManager,
								   IStateMachineDispatcher dispatcher,
								   StateMachineTreeCollection trees,
								   StaysInMemory stays,
								   SchedulerClock clock,
								   Labels labels,
								   StateMachineClass stateMachineClass,
								   int poked)
	{
		var result = await scopeManager.Start(stateMachineClass, SecurityContext.Standard);
		var tree = trees.Find(stateMachineClass.SessionId);

		// No time passes before the event was handled, so the tree is not suspended before it got the event.
		if (poked > 0)
		{
			await dispatcher.Dispatch(stateMachineClass.SessionId, new IncomingEvent(new EventEntity(@"ping")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: @"poked", poked);
		}

		var ended = result.GetResult().AsTask();

		await clock.AdvanceUntil(ended, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => ended);

		if (tree is not null)
		{
			stays.Track(tree);

			await tree.Ended;
		}
	}

	/// <summary>Keeps nothing of what it is given.</summary>
	private sealed class NoSharedServices : IStateMachineDirectory, ISuspendedEventScheduler
	{
	#region Interface IStateMachineDirectory

		public IAsyncEnumerable<SessionId> ReadLostTrees() => AsyncSequence.Of<SessionId>();

		public IAsyncEnumerable<SessionId> ReadUnfinishedTrees() => AsyncSequence.Of<SessionId>();

		public ValueTask<bool> Claim(SessionId rootSessionId, SessionId sessionId) => default;

		public ValueTask<SessionId?> FindRoot(SessionId sessionId) => default;

		public ValueTask MachineEnded(SessionId sessionId) => default;

		public ValueTask ResumeFailed(SessionId rootSessionId, bool nothingKept) => default;

		public ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle) => default;

	#endregion

	#region Interface ISuspendedEventScheduler

		public async IAsyncEnumerable<DueEvent> ReadDueEvents()
		{
			await Task.CompletedTask;

			yield break;
		}

		public ValueTask CompleteEvent(DueEvent dueEvent) => default;

		public ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents) => default;

		public ValueTask CancelEvent(SessionId sessionId, SendId sendId) => default;

	#endregion
	}

	/// <summary>Lives as long as the interpreter of a state machine that holds it.</summary>
	[InstantiatedByIoC]
	private sealed class InterpreterWitness : INotifyStateChanged
	{
		public required StaysInMemory Stays
		{
			[SetByIoC] init => value.Track(this);
		}

	#region Interface INotifyStateChanged

		public ValueTask OnChanged(StateMachineInterpreterState state) => default;

	#endregion
	}

	private sealed class StaysInMemory
	{
		private readonly List<WeakReference> _references = [];

		public int Seen
		{
			get
			{
				lock (_references)
				{
					return _references.Count;
				}
			}
		}

		public void Track(object instance)
		{
			lock (_references)
			{
				_references.Add(new WeakReference(instance));
			}
		}

		public async Task WaitUntilNoneIsAlive()
		{
			// The last continuations of a stay run after its result is known; each round lets them finish before it collects.
			for (var round = 0; round < 50 && Alive() > 0; round++)
			{
				await Task.Yield();

				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();
			}

			Assert.AreEqual(expected: 0, Alive(), $"Objects of earlier stays are still in memory: {Describe()}.");
		}

		/// <summary>The objects that are alive, by the order in which they were seen.</summary>
		private string Describe()
		{
			lock (_references)
			{
				return string.Join(
					separator: ", ",
					_references.Select((reference, index) => (reference.Target, index))
							   .Where(entry => entry.Target is not null)
							   .Select(entry => $"#{entry.index} of {_references.Count} {entry.Target!.GetType().Name}"));
			}
		}

		private int Alive()
		{
			lock (_references)
			{
				return _references.Count(reference => reference.IsAlive);
			}
		}
	}
}
