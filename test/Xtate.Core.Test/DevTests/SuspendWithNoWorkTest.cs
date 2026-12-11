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
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A host that suspends a tree of state machines as soon as it has no work. Each start and each resume is a command
///     to the host; its result says whether the tree was suspended or ended.
/// </summary>
[TestClass]
public class SuspendWithNoWorkTest
{
	private const string ParentWithChild = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
										     <state id="p">
										       <invoke id="c" type="scxml">
										         <content>
										           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
										             <state id="s1">
										               <transition event="work" target="s2" />
										             </state>
										             <state id="s2">
										               <onentry><log label="s2" /></onentry>
										               <transition event="next" target="f" />
										             </state>
										             <final id="f" />
										           </scxml>
										         </content>
										       </invoke>
										       <transition event="go"><send event="work" target="#_c" /></transition>
										       <transition event="next"><send event="next" target="#_c" /></transition>
										       <transition event="done.invoke.c" target="fin" />
										       <transition event="error" target="failed" />
										     </state>
										     <final id="fin"><onentry><log label="fin" /></onentry></final>
										     <final id="failed"><onentry><log label="failed" /></onentry></final>
										   </scxml>
										   """;

	private const string WithDelayedEvent = """
											<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
											  <state id="s">
											    <onentry><send event="late" delay="3600s" /></onentry>
											    <transition event="late"><log label="late" /></transition>
											    <transition event="ping"><log label="ping" /></transition>
											    <transition event="finish" target="fin" />
											    <transition event="error" target="failed" />
											  </state>
											  <final id="fin"><onentry><log label="fin" /></onentry></final>
											  <final id="failed"><onentry><log label="failed" /></onentry></final>
											</scxml>
											""";

	private const string WithEventSoon = """
										 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										   <state id="s">
										     <onentry><send event="soon" delay="90s" /></onentry>
										     <transition event="soon"><log label="soon" /></transition>
										     <transition event="error" target="failed" />
										   </state>
										   <final id="failed"><onentry><log label="failed" /></onentry></final>
										 </scxml>
										 """;

	private const string WithCancelledEvent = """
											  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
											    <state id="s">
											      <onentry><send id="late-send" event="late" delay="3600s" /></onentry>
											      <transition event="stop" target="fin"><cancel sendid="late-send" /></transition>
											      <transition event="error" target="failed" />
											    </state>
											    <final id="fin" />
											    <final id="failed"><onentry><log label="failed" /></onentry></final>
											  </scxml>
											  """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task TreeWithNoWork_IsSuspendedAndGoesOnWhenItIsResumedWithAnEvent()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"suspend-with-no-work");
		var labels = new Labels();

		var suspendedEvents = new SuspendedEvents();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, suspendedEvents, clock);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();

		// Started: the parent and the child it invokes wait for an event, so the tree is suspended after its idle time.
		var started = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithChild) { SessionId = sessionId }, SecurityContext.Standard);
		var tree = (await container.GetRequiredService<StateMachineTrees>()).Find(sessionId);

		Assert.IsNotNull(tree);

		// The root is suspended first; the service is told once the invoked machine left the memory too.
		await SuspendedAfterIdleTime(clock, started);
		await tree.Ended;
		Assert.IsTrue(storageProvider.ContainsPartition("sm-" + sessionId), message: "The storage of the suspended machine was removed.");

		// Whoever sends an event to a machine of the tree learns that the root is to be resumed first.
		var suspendedWith = suspendedEvents.TreesSuspendedWith(sessionId);

		Assert.AreEqual(expected: 1, suspendedWith.Count);
		Assert.AreEqual(expected: 2, suspendedWith[0].Count);
		CollectionAssert.Contains(suspendedWith[0].ToList(), sessionId);

		// Resumed for "go": the parent passes the work to the child, the child does it, and the tree is suspended again.
		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(collection, sessionId, name: @"go");
		await labels.WaitFor(label: @"s2", count: 1);

		await SuspendedAfterIdleTime(clock, resumed);
		Assert.AreEqual(expected: 1, labels.Count(@"s2"));

		// Resumed for "next": the child ends, then the parent; nothing of the machine is left.
		var last = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(collection, sessionId, name: @"next");
		await last.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
		Assert.IsFalse(storageProvider.ContainsPartition("sm-" + sessionId), message: "The storage of the ended machine was kept.");

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventOfSuspendedMachine_IsHandedOverAndCancelledWhenTheMachineEnded()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"suspend-hands-over-delayed-event");
		var labels = new Labels();
		var suspendedEvents = new SuspendedEvents();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, suspendedEvents, clock);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();

		var startedAt = clock.GetUtcNow().UtcDateTime;
		var started = await scopeManager.Start(new ScxmlStringStateMachine(WithDelayedEvent) { SessionId = sessionId }, SecurityContext.Standard);

		// A delayed event that is not to be sent soon is no work: the machine is suspended, and the event is handed over
		// with its time.
		await SuspendedAfterIdleTime(clock, started);

		var handedOver = suspendedEvents.ScheduledBy(sessionId);

		Assert.AreEqual(expected: 1, handedOver.Count);
		Assert.AreEqual(expected: "late", handedOver[0].Name.ToString());
		Assert.AreEqual(expected: 3600000, handedOver[0].DelayMs);
		Assert.IsGreaterThanOrEqualTo(startedAt.AddHours(1), handedOver[0].FireOn);
		Assert.IsLessThanOrEqualTo(clock.GetUtcNow().UtcDateTime.AddHours(1), handedOver[0].FireOn);
		Assert.AreEqual(expected: 0, suspendedEvents.CancelledBy(sessionId));
		Assert.AreEqual(sessionId, suspendedEvents.RootsOf(sessionId)[0]);

		// The event left the machine: suspended once more, the machine has nothing to hand over.
		var resumedForPing = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(collection, sessionId, name: @"ping");
		await labels.WaitFor(label: @"ping", count: 1);

		await SuspendedAfterIdleTime(clock, resumedForPing);
		Assert.AreEqual(expected: 1, labels.Count(@"ping"));
		Assert.AreEqual(expected: 1, suspendedEvents.ScheduledBy(sessionId).Count);

		// The time of the event has come while the machine was not in memory: resumed, it does not send the event it
		// handed over.
		clock.Advance(TimeSpan.FromHours(2));

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(collection, sessionId, name: @"finish");
		await resumed.GetResult();

		Assert.AreEqual(expected: 0, labels.Count(@"late"));
		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
		Assert.AreEqual(expected: 1, suspendedEvents.ScheduledBy(sessionId).Count);
		Assert.AreEqual(expected: 1, suspendedEvents.CancelledBy(sessionId));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventThatWasNotTakenOver_StaysWithTheMachineThatWorksOn()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"suspend-hand-over-refused");
		var labels = new Labels();
		var suspendedEvents = new SuspendedEvents { Refuses = true };
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, suspendedEvents, clock);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(WithDelayedEvent) { SessionId = sessionId }, SecurityContext.Standard);

		// The tree settles, but its delayed event is refused: the machine is not suspended.
		var result = started.GetResult().AsTask();

		await clock.AdvanceUntil(suspendedEvents.Refused, IdleTimeout);

		Assert.IsFalse(result.IsCompleted);
		Assert.AreEqual(expected: 0, suspendedEvents.ScheduledBy(sessionId).Count);

		// It works on and still has the event: after the next event it is idle again, hands the event over and is suspended.
		// While the tree settles it takes the events of state machines only, so this one is sent as one of them.
		suspendedEvents.Refuses = false;

		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"ping")) { Type = EventType.External, OriginType = Const.ScxmlIoProcessorId }, CancellationToken.None);
		await labels.WaitFor(label: @"ping", count: 1);

		await clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);

		var handedOver = suspendedEvents.ScheduledBy(sessionId);

		Assert.AreEqual(expected: 1, handedOver.Count);
		Assert.AreEqual(expected: "late", handedOver[0].Name.ToString());
		Assert.AreEqual(expected: 0, labels.Count(@"late"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task TreeThatSettles_RefusesAnEventFromOutsideAndWorksOnAfterAnEventOfAStateMachine()
	{
		var sessionId = SessionId.FromString(@"suspend-settling-refuses");
		var labels = new Labels();
		var suspendedEvents = new SuspendedEvents();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, suspendedEvents, clock);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();

		// The tree settles and stays so while its delayed event is being taken over.
		suspendedEvents.Hold();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(WithDelayedEvent) { SessionId = sessionId }, SecurityContext.Standard);
		var result = started.GetResult().AsTask();

		await clock.AdvanceUntil(suspendedEvents.Asked, IdleTimeout);

		// The sender of an event from outside is told at once, and sends it again later.
		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => Send(collection, sessionId, name: @"ping").AsTask());
		Assert.AreEqual(expected: 0, labels.Count(@"ping"));

		// An event of a state machine is taken; with it something happened in the tree, so the tree is not suspended.
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"ping")) { Type = EventType.External, OriginType = Const.ScxmlIoProcessorId }, CancellationToken.None);
		await labels.WaitFor(label: @"ping", count: 1);

		suspendedEvents.Release();

		// It works on, and every event is let in again; the delayed event stays handed over.
		await Send(collection, sessionId, name: @"ping", untilLetIn: true);
		await labels.WaitFor(label: @"ping", count: 2);

		Assert.IsFalse(result.IsCompleted);
		Assert.AreEqual(expected: 1, suspendedEvents.ScheduledBy(sessionId).Count);

		// Idle again, it is suspended, and then lets no event in.
		await clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);

		Assert.AreEqual(expected: 1, suspendedEvents.ScheduledBy(sessionId).Count);
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventThatIsToBeSentSoon_KeepsTheTreeAndIsSentByTheMachineItself()
	{
		var sessionId = SessionId.FromString(@"suspend-delayed-event-soon");
		var labels = new Labels();
		var suspendedEvents = new SuspendedEvents();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, suspendedEvents, clock);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		// When the idle time of the tree is up, the event is to be sent within one more idle time.
		var started = await scopeManager.Start(new ScxmlStringStateMachine(WithEventSoon) { SessionId = sessionId }, SecurityContext.Standard);

		await SuspendedAfterIdleTime(clock, started);

		Assert.AreEqual(expected: 1, labels.Count(@"soon"));
		Assert.AreEqual(expected: 0, suspendedEvents.ScheduledBy(sessionId).Count);
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventThatWasHandedOver_IsCancelledWhereItIsNow()
	{
		var sessionId = SessionId.FromString(@"suspend-cancels-handed-over");
		var labels = new Labels();
		var suspendedEvents = new SuspendedEvents();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, suspendedEvents, clock);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(WithCancelledEvent) { SessionId = sessionId }, SecurityContext.Standard);

		await SuspendedAfterIdleTime(clock, started);

		Assert.AreEqual(expected: 1, suspendedEvents.ScheduledBy(sessionId).Count);
		Assert.AreEqual(expected: 0, suspendedEvents.SendsCancelledBy(sessionId).Count);

		// The resumed machine cancels the event it does not have any more.
		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(collection, sessionId, name: @"stop");
		await resumed.GetResult();

		CollectionAssert.AreEqual(new[] { "late-send" }, suspendedEvents.SendsCancelledBy(sessionId).Select(sendId => sendId.Value).ToArray());
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	/// <summary>
	///     The options of a host are a service the container builds, as StateMachineOptionsModule registers them, not a
	///     constant: the tree gets its idle time from such a service too.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task IdleTimeFromAServiceTheContainerBuilds_TreeIsSuspended()
	{
		var sessionId = SessionId.FromString(@"suspend-idle-time-from-service");
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), new Labels(), new SuspendedEvents(), clock, idleTimeoutIsConstant: false);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var started = await scopeManager.Start(new ScxmlStringStateMachine(WithDelayedEvent) { SessionId = sessionId }, SecurityContext.Standard);

		await SuspendedAfterIdleTime(clock, started);

		await host.Stop();
	}

	private static Container CreateContainer(IStorageProvider storageProvider,
											 Labels labels,
											 SuspendedEvents suspendedEvents,
											 SchedulerClock clock,
											 bool idleTimeoutIsConstant = true) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																				 {
																					 services.AddConstant(storageProvider);
																					 services.AddConstant(
																						 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));

																					 if (idleTimeoutIsConstant)
																					 {
																						 services.AddConstant(Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
																					 }
																					 else
																					 {
																						 services.AddSharedImplementation<IdleTimeoutOption>(SharedWithin.Scope).For<ISuspendOnIdleTimeout>();
																					 }

																					 services.AddConstant<IStateMachineCentral>(suspendedEvents);
																					 services.AddConstant<ILogController>(labels);
																					 services.AddConstant<TimeProvider>(clock);
																				 });

	/// <summary>Lets the idle time of the tree pass, as often as the tree needs it, until the tree is suspended.</summary>
	private static async Task SuspendedAfterIdleTime(SchedulerClock clock, StateMachineResult stay)
	{
		var result = stay.GetResult().AsTask();

		await clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);
	}

	private static ValueTask Send(IStateMachineCollection collection, SessionId sessionId, string name) =>
		collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

	/// <summary>Sends the event as its sender does: again, as long as it is refused.</summary>
	private static async Task Send(IStateMachineCollection collection,
								   SessionId sessionId,
								   string name,
								   bool untilLetIn)
	{
		while (untilLetIn)
		{
			try
			{
				await Send(collection, sessionId, name);

				return;
			}
			catch (EventRefusedException)
			{
				await Task.Yield();
			}
		}
	}

	private sealed class IdleTimeoutOption : ISuspendOnIdleTimeout
	{
	#region Interface ISuspendOnIdleTimeout

		TimeSpan ISuspendOnIdleTimeout.IdleTimeout => IdleTimeout;

	#endregion
	}
}
