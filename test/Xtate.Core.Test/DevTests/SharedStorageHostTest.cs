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
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     Hosts that share the storage of their state machines. A host tells the directory they share
///     (<see cref="IStateMachineDirectory" />) which state machines are in its memory, refuses an event for one that is
///     not, and is suspended as a whole with everything that is in its memory.
/// </summary>
[TestClass]
public class SharedStorageHostTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="entered" /></onentry>
								       <transition event="ping"><log label="ping" /></transition>
								       <transition event="busy"><log label="busy" /></transition>
								       <transition event="finish" target="fin" />
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	private const string ParentWithChild = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
										     <state id="p">
										       <invoke id="c" type="scxml">
										         <content>
										           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
										             <state id="s1"><onentry><log label="child-entered" /></onentry></state>
										           </scxml>
										         </content>
										       </invoke>
										       <transition event="error" target="failed" />
										     </state>
										     <final id="failed"><onentry><log label="failed" /></onentry></final>
										   </scxml>
										   """;

	private const string ParentWithListeningChild = """
													<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
													  <state id="p">
													    <invoke id="c" type="scxml">
													      <content>
													        <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
													          <state id="s1">
													            <onentry><log label="child-entered" /></onentry>
													            <transition event="ping"><log label="child-ping" /></transition>
													          </state>
													        </scxml>
													      </content>
													    </invoke>
													    <transition event="error" target="failed" />
													  </state>
													  <final id="failed"><onentry><log label="failed" /></onentry></final>
													</scxml>
													""";

	private const string ParentWithReportingChild = """
													<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
													  <state id="p">
													    <invoke id="c" type="scxml">
													      <content>
													        <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
													          <state id="s1">
													            <onentry><log label="child-entered" /></onentry>
													            <transition event="work">
													              <log label="child-busy" />
													              <send event="report" target="#_parent" />
													              <log label="child-reported" />
													            </transition>
													            <transition event="error"><log label="child-error" /></transition>
													          </state>
													        </scxml>
													      </content>
													    </invoke>
													    <transition event="report"><log label="report" /></transition>
													    <transition event="error" target="failed" />
													  </state>
													  <final id="failed"><onentry><log label="failed" /></onentry></final>
													</scxml>
													""";

	private const string WithEventLater = """
										  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										    <state id="s">
										      <onentry><send event="late" delay="3600s" /><log label="entered" /></onentry>
										      <transition event="late"><log label="late" /></transition>
										      <transition event="error" target="failed" />
										    </state>
										    <final id="failed"><onentry><log label="failed" /></onentry></final>
										  </scxml>
										  """;

	/// <summary>Its delayed event is to be sent within the idle time: the tree is not suspended for having no work.</summary>
	private const string WithEventSoon = """
										 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										   <state id="s">
										     <onentry><send event="soon" delay="10s" /><log label="entered" /></onentry>
										     <transition event="soon"><log label="soon" /></transition>
										     <transition event="error" target="failed" />
										   </state>
										   <final id="failed"><onentry><log label="failed" /></onentry></final>
										 </scxml>
										 """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StateMachine_IsClaimedBeforeItRunsAndEachTimeItIsResumed()
	{
		var sessionId = SessionId.FromString(@"shared-claimed");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();
		var enteredWhenClaimed = -1;

		sharedServices.OnClaim = _ => enteredWhenClaimed = labels.Count(@"entered");

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, clock);
		var scopeManager = await StartHost(container);

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 1);

		Assert.AreEqual(expected: 0, enteredWhenClaimed);
		CollectionAssert.AreEqual(new[] { sessionId }, sharedServices.ClaimedIn(sessionId).ToArray());

		await SuspendedAfterIdleTime(clock, started);

		CollectionAssert.AreEqual(new[] { true }, sharedServices.IdleOfSuspended(sessionId).ToArray());

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		await Send(dispatcher, sessionId, name: @"finish");
		await resumed.GetResult();

		CollectionAssert.AreEqual(new[] { "claimed:shared-claimed", "suspended:shared-claimed", "claimed:shared-claimed" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 1, sharedServices.MachineEndedCount(sessionId));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task InvokedStateMachine_IsClaimedInTheTreeOfItsRoot()
	{
		var sessionId = SessionId.FromString(@"shared-invoked");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);

		await scopeManager.Start(new ScxmlStringStateMachine(ParentWithChild) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"child-entered", count: 1);

		var startedInTree = sharedServices.ClaimedInTreeOf(sessionId);

		Assert.AreEqual(expected: 2, startedInTree.Count);
		Assert.AreEqual(sessionId, startedInTree[0]);
		Assert.AreNotEqual(sessionId, startedInTree[1]);
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StateMachineInMemoryOfAnotherHost_IsNotResumedAndNothingOfItIsTouched()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"shared-in-another-host");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		sharedServices.InAnotherHost.Add(sessionId);

		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask());

		// The other host has the machine: this one neither says that it ended or is suspended, nor removes its storage.
		Assert.IsNull(trees.Find(sessionId));
		Assert.IsTrue(storageProvider.ContainsPartition("sm-" + sessionId.Value));
		Assert.AreEqual(expected: 0, sharedServices.MachineEndedCount(sessionId));
		Assert.AreEqual(expected: 1, sharedServices.TreesSuspendedWith(sessionId).Count);
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => Send(dispatcher, sessionId, name: @"ping").AsTask());

		// Once the other host gave it up, it is resumed here and goes on.
		sharedServices.InAnotherHost.Clear();

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(dispatcher, sessionId, name: @"finish");
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StateMachineWhoseStorageIsLocked_IsNotResumedAndTheCallerLearnsThatItIsInAnotherHost()
	{
		var storageProvider = new LockingStorage(new StateMachinePersistenceTest.TestStorage());
		var sessionId = SessionId.FromString(@"shared-storage-locked");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		// Another host resumed the machine: the storage gives what the machine keeps only to that host.
		storageProvider.LockedPartition = "sm-" + sessionId.Value;

		var notHere = await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask());

		Assert.IsNull(notHere.GetHostUri("http"));

		// The directory did not know that host: this one gives the claim back.
		Assert.IsNull(trees.Find(sessionId));
		CollectionAssert.AreEqual(
			new[] { "claimed:shared-storage-locked", "suspended:shared-storage-locked", "claimed:shared-storage-locked", "resume-failed:shared-storage-locked" },
			sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 0, sharedServices.MachineEndedCount(sessionId));

		// An event for it does not resume it either: who brought the event learns where the machine is not.
		// When the storage tells which host has the machine, the one who brought the event learns it too.
		storageProvider.LockedBy = new Uri("http://other.example/");

		var elsewhere = await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => Send(dispatcher, sessionId, name: @"ping").AsTask());

		Assert.AreEqual(expected: "http://other.example/", elsewhere.GetHostUri("http")?.AbsoluteUri);
		Assert.AreEqual(expected: 6, sharedServices.Log.Count);
		Assert.AreEqual(expected: "resume-failed:shared-storage-locked", sharedServices.Log[5]);

		// A new state machine does not take the session either.
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard)
																							  .AsTask());

		Assert.IsNull(trees.Find(sessionId));
		Assert.AreEqual(expected: 8, sharedServices.Log.Count);
		Assert.AreEqual(expected: "resume-failed:shared-storage-locked", sharedServices.Log[7]);

		// Once the other host suspended it, it is resumed here and goes on.
		storageProvider.LockedPartition = null;

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(dispatcher, sessionId, name: @"finish");
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task NewStateMachineRefusedByTheService_IsNotStartedAndIsNotToldToHaveEnded()
	{
		var sessionId = SessionId.FromString(@"shared-new-refused");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();

		sharedServices.InAnotherHost.Add(sessionId);

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard)
																							  .AsTask());

		Assert.IsNull(trees.Find(sessionId));
		Assert.AreEqual(expected: 0, labels.Count(@"entered"));
		Assert.AreEqual(expected: 0, sharedServices.MachineEndedCount(sessionId));
		Assert.AreEqual(expected: 0, sharedServices.Log.Count);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task InvokedStateMachineWhoseClaimFails_EndsAndNothingOfItIsKept()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"shared-invoked-refused");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder { RefusesInvoked = true };

		await using var container = CreateContainer(storageProvider, labels, sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);

		// The tree is in this host: the invoked machine failed to start, as any other, and its invoke tells the parent.
		var stay = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithChild) { SessionId = sessionId }, SecurityContext.Standard);
		await stay.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"failed"));
		Assert.AreEqual(expected: 0, labels.Count(@"child-entered"));

		var child = sharedServices.RefusedInvoked.Single();

		Assert.AreEqual(expected: 1, sharedServices.MachineEndedCount(child));
		Assert.AreEqual(expected: 1, sharedServices.MachineEndedCount(sessionId));
		Assert.AreEqual(expected: 1, sharedServices.EventsDroppedFor(child));
		Assert.AreEqual(expected: 1, sharedServices.EventsDroppedFor(sessionId));
		Assert.IsFalse(storageProvider.ContainsPartition("sm-" + sessionId.Value));
		Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(child));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task RootThatCannotBeResumed_IsToldAsNotResumedAndNotAsSuspended()
	{
		var storageProvider = new LockingStorage(new StateMachinePersistenceTest.TestStorage());
		var sessionId = SessionId.FromString(@"shared-resume-failed");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		// What the machine is built from cannot be read.
		storageProvider.FailingKey = @"smd";

		await Assert.ThrowsAsync<Exception>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask());

		// The service is not told a suspend it would answer with the next resume, and no state machine that ended.
		CollectionAssert.AreEqual(
			new[] { "claimed:shared-resume-failed", "suspended:shared-resume-failed", "claimed:shared-resume-failed", "resume-failed:shared-resume-failed" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 0, sharedServices.MachineEndedCount(sessionId));
		Assert.IsNull(trees.Find(sessionId));

		// It is suspended as before: the next resume has it.
		storageProvider.FailingKey = null;

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(dispatcher, sessionId, name: @"finish");
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task RootOfWhichNothingIsKept_IsNotResumedAndTheServiceDecidesWhatThatMeans()
	{
		var sessionId = SessionId.FromString(@"shared-nothing-kept");
		var sharedServices = new SharedServicesRecorder();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), new Labels(), sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		await Assert.ThrowsExactlyAsync<PersistenceException>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask());

		// Another host may find what this one does not: nobody says that the state machine ended.
		CollectionAssert.AreEqual(new[] { "claimed:shared-nothing-kept", "nothing-kept:shared-nothing-kept" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 0, sharedServices.MachineEndedCount(sessionId));
		Assert.IsNull(trees.Find(sessionId));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventWhileTheEndOfItsStateMachineIsBeingTold_IsRefusedAtOnceAndResumesNothing()
	{
		var sessionId = SessionId.FromString(@"shared-event-at-the-end");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		sharedServices.HoldEnded();

		var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 1);
		await Send(dispatcher, sessionId, name: @"finish");
		await sharedServices.EndedAsked;

		// The machine is gone from memory, and the directory does not know yet that it ended: it still tells its root.
		// The event does not wait for the end of the stay, which may wait for the event: the sender is told at once.
		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => Send(dispatcher, sessionId, name: @"ping").AsTask());

		sharedServices.ReleaseEnded();
		await stay.GetResult();

		// Now the directory knows no such state machine: the event resumes nothing.
		await Send(dispatcher, sessionId, name: @"ping");

		CollectionAssert.AreEqual(new[] { "claimed:shared-event-at-the-end" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 1, sharedServices.MachineEndedCount(sessionId));
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task InvokedStateMachineSendsToItsParentThatLeftTheMemoryAlready_TheTreeIsSuspendedAllTheSame()
	{
		var sessionId = SessionId.FromString(@"shared-child-sends-to-gone-parent");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var stay = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithReportingChild) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"child-entered", count: 1);

		var child = sharedServices.ClaimedInTreeOf(sessionId)[1];

		// The invoked machine is in the middle of its work when the tree is told to suspend: the parent leaves first.
		labels.Hold(@"child-busy");
		await Send(dispatcher, child, name: @"work");
		await labels.WaitFor(label: @"child-busy", count: 1);

		var suspend = trees.SuspendTree(sessionId).AsTask();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());

		// Now it sends to the parent, which is not in memory. The event does not wait for the tree, which waits for
		// this machine: the tree is suspended, and the directory was told of one stay.
		labels.Release();
		await suspend;

		CollectionAssert.AreEqual(new[] { "claimed:shared-child-sends-to-gone-parent", $"claimed:{child.Value}", "suspended:shared-child-sends-to-gone-parent" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 0, labels.Count(@"report"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task InvokedStateMachineSendsToItsParentThatIsBeingResumedAlready_TheTreeIsSuspendedFirst()
	{
		var sessionId = SessionId.FromString(@"shared-child-sends-to-resumed-parent");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, new SchedulerClock());
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var stay = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithReportingChild) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"child-entered", count: 1);

		var child = sharedServices.ClaimedInTreeOf(sessionId)[1];

		labels.Hold(@"child-busy");
		await Send(dispatcher, child, name: @"work");
		await labels.WaitFor(label: @"child-busy", count: 1);

		var suspend = trees.SuspendTree(sessionId).AsTask();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());

		// The parent left, and somebody resumes it already: that start waits for the end of the tree. The event of the
		// invoked machine does not wait for that start, or the tree would never end.
		var resume = scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask();

		labels.Release();
		await suspend;

		var resumed = await resume;

		Assert.AreEqual(expected: 0, labels.Count(@"report"));
		Assert.AreEqual(expected: "suspended:shared-child-sends-to-resumed-parent", sharedServices.Log[2]);
		Assert.AreEqual(expected: "claimed:shared-child-sends-to-resumed-parent", sharedServices.Log[3]);

		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => resumed.GetResult().AsTask());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspendedWhileTheSuspendOfATreeIsBeingTold_IsSuspendedOnlyWhenTheServiceKnows()
	{
		var sessionId = SessionId.FromString(@"shared-host-waits-for-tree");
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), new Labels(), sharedServices, clock);
		var scopeManager = await StartHost(container);
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();

		sharedServices.HoldSuspended();

		// The tree suspended itself and left the memory; the directory is being told.
		await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await clock.AdvanceUntil(sharedServices.SuspendedAsked, IdleTimeout);

		var suspend = host.Suspend().AsTask();

		Assert.IsFalse(suspend.IsCompleted);

		sharedServices.ReleaseSuspended();
		await suspend;

		CollectionAssert.AreEqual(new[] { "claimed:shared-host-waits-for-tree", "suspended:shared-host-waits-for-tree" }, sharedServices.Log.ToArray());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventThatComesWhileTheHostIsSuspended_ResumesNothingAfterTheHostIsSuspended()
	{
		var sessionId = SessionId.FromString(@"shared-event-at-host-suspend");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		// The event is on its way to resume the machine when the host is suspended.
		sharedServices.HoldRoot();

		var asked = sharedServices.RootAsked(times: 1);
		var send = Send(dispatcher, sessionId, name: @"ping").AsTask();

		await asked;
		await host.Suspend();

		sharedServices.ReleaseRoot();

		// A host that is suspended has nothing in memory, and claims nothing: the sender sends the event again.
		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => send);
		CollectionAssert.AreEqual(new[] { "claimed:shared-event-at-host-suspend", "suspended:shared-event-at-host-suspend" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 0, labels.Count(@"ping"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task NewStartOverSuspendedSession_IsRefusedAndWhatIsKeptStays()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"shared-new-over-suspended");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		// A new state machine with the session of a suspended one would take over its state and give it new permissions.
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.FullAccess).AsTask());

		Assert.IsTrue(storageProvider.ContainsPartition("sm-" + sessionId.Value));
		Assert.AreEqual(expected: 0, sharedServices.MachineEndedCount(sessionId));
		CollectionAssert.AreEqual(
			new[]
			{
				"claimed:shared-new-over-suspended", "suspended:shared-new-over-suspended", "claimed:shared-new-over-suspended", "resume-failed:shared-new-over-suspended"
			}, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));

		// The suspended one is still there, and goes on when it is resumed.
		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(dispatcher, sessionId, name: @"finish");
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventForSessionTheServiceDoesNotKnow_ResumesNothing()
	{
		var sessionId = SessionId.FromString(@"shared-never-seen");
		var sharedServices = new SharedServicesRecorder();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), new Labels(), sharedServices, new SchedulerClock());
		await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		// As an event for a session that never was: it is not refused, the sender has nothing to send again.
		await Send(dispatcher, sessionId, name: @"ping");

		Assert.AreEqual(expected: 0, sharedServices.Log.Count);
		Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventForSuspendedStateMachine_ResumesItAndIsHandled()
	{
		var sessionId = SessionId.FromString(@"shared-event-resumes");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		await Send(dispatcher, sessionId, name: @"ping");
		await labels.WaitFor(label: @"ping", count: 1);

		// It went on in its state, and the directory was told that it is in this host again.
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));
		CollectionAssert.AreEqual(new[] { "claimed:shared-event-resumes", "suspended:shared-event-resumes", "claimed:shared-event-resumes" }, sharedServices.Log.ToArray());

		await Send(dispatcher, sessionId, name: @"finish");
		await labels.WaitFor(label: @"fin", count: 1);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventsAtOnceForSuspendedStateMachine_ResumeItOnceAndAreAllHandled()
	{
		const int events = 8;

		var storageProvider = new LockingStorage(new StateMachinePersistenceTest.TestStorage());
		var sessionId = SessionId.FromString(@"shared-events-at-once");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await SuspendedAfterIdleTime(clock, started);

		// Every event finds the machine not in memory, and they all go to resume it at the same moment.
		var allAsked = sharedServices.RootAsked(events);
		var permissionsReadBefore = storageProvider.Opened(@"sec");

		sharedServices.HoldRoot();

		var sends = Enumerable.Range(start: 0, events).Select(_ => Task.Run(() => Send(dispatcher, sessionId, name: @"ping").AsTask())).ToArray();

		await allAsked;
		sharedServices.ReleaseRoot();
		await Task.WhenAll(sends);
		await labels.WaitFor(label: @"ping", events);

		// One resume: it reads the permissions the machine keeps once, and the service is told once.
		Assert.AreEqual(expected: 1, storageProvider.Opened(@"sec") - permissionsReadBefore);
		CollectionAssert.AreEqual(new[] { "claimed:shared-events-at-once", "suspended:shared-events-at-once", "claimed:shared-events-at-once" }, sharedServices.Log.ToArray());
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventForSuspendedInvokedStateMachine_ResumesTheRootOfItsTreeAndIsHandled()
	{
		var sessionId = SessionId.FromString(@"shared-event-for-invoked");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithListeningChild) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"child-entered", count: 1);

		var child = sharedServices.ClaimedInTreeOf(sessionId)[1];
		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		// The root is suspended first; the tree is, once the invoked machine left the memory too.
		await SuspendedAfterIdleTime(clock, started);
		await tree.Ended;

		// Only the root can be resumed: the directory says which one it is, and the invoked machine comes with it.
		await Send(dispatcher, child, name: @"ping");
		await labels.WaitFor(label: @"child-ping", count: 1);

		Assert.AreEqual(expected: 1, labels.Count(@"child-entered"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StateMachineResumedWhileItsSuspendIsBeingTold_IsClaimedOnlyAfterIt()
	{
		var sessionId = SessionId.FromString(@"shared-order");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		sharedServices.HoldSuspended();

		await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await clock.AdvanceUntil(sharedServices.SuspendedAsked, IdleTimeout);

		// The service does not know yet that the tree is suspended: a new stay of the session waits for that.
		var resume = scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask();

		sharedServices.ReleaseSuspended();

		var resumed = await resume;

		CollectionAssert.AreEqual(new[] { "claimed:shared-order", "suspended:shared-order", "claimed:shared-order" }, sharedServices.Log.ToArray());

		await Send(dispatcher, sessionId, name: @"finish");
		await resumed.GetResult();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspended_EveryTreeIsSuspendedThoughItHasWorkAndEveryDelayedEventIsHandedOver()
	{
		var later = SessionId.FromString(@"shared-host-later");
		var soon = SessionId.FromString(@"shared-host-soon");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, sharedServices, clock);
		var scopeManager = await StartHost(container);
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var laterStay = await scopeManager.Start(new ScxmlStringStateMachine(WithEventLater) { SessionId = later }, SecurityContext.Standard);
		var soonStay = await scopeManager.Start(new ScxmlStringStateMachine(WithEventSoon) { SessionId = soon }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 2);

		// No idle time passes: the trees do not suspend themselves, and the event of one of them is due within it.
		await host.Suspend();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => laterStay.GetResult().AsTask());
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => soonStay.GetResult().AsTask());

		Assert.AreEqual(expected: "late", sharedServices.ScheduledBy(later).Single().Name.ToString());
		Assert.AreEqual(expected: "soon", sharedServices.ScheduledBy(soon).Single().Name.ToString());
		CollectionAssert.AreEqual(new[] { false }, sharedServices.IdleOfSuspended(later).ToArray());
		CollectionAssert.AreEqual(new[] { false }, sharedServices.IdleOfSuspended(soon).ToArray());

		// The events are with the scheduler now: the time that passes sends none of them here.
		clock.Advance(TimeSpan.FromHours(2));

		Assert.AreEqual(expected: 0, labels.Count(@"soon"));
		Assert.AreEqual(expected: 0, labels.Count(@"late"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));
		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => Send(dispatcher, soon, name: @"ping").AsTask());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspendedWhileAnEventWaitsInTheQueue_TheEventIsKeptAndTheTreeIsNotToldIdle()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"shared-host-queued");
		var labels = new Labels();
		var sharedServices = new SharedServicesRecorder();

		await using (var container = CreateContainer(storageProvider, labels, sharedServices, new SchedulerClock()))
		{
			var scopeManager = await StartHost(container);
			var host = await container.GetRequiredService<IPersistedStateMachineHost>();
			var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

			var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
			await labels.WaitFor(label: @"entered", count: 1);

			// The machine is in the middle of an event when the next one comes and the host is suspended.
			labels.Hold(@"busy");
			await Send(dispatcher, sessionId, name: @"busy");
			await labels.WaitFor(label: @"busy", count: 1);
			await Send(dispatcher, sessionId, name: @"ping");

			var suspend = host.Suspend().AsTask();

			labels.Release();
			await suspend;

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());
			CollectionAssert.AreEqual(new[] { false }, sharedServices.IdleOfSuspended(sessionId).ToArray());
		}

		await using (var container = CreateContainer(storageProvider, labels, sharedServices, new SchedulerClock()))
		{
			var scopeManager = await StartHost(container);

			// Whichever host resumes the tree finds the event: it was handled before the suspend, or it is handled now.
			await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
			await labels.WaitFor(label: @"ping", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(@"ping"));
			Assert.AreEqual(expected: 0, labels.Count(@"failed"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	private static async Task<IStateMachineScopeManager> StartHost(Container container)
	{
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		return await container.GetRequiredService<IStateMachineScopeManager>();
	}

	private static Container CreateContainer(IStorageProvider storageProvider,
											 Labels labels,
											 SharedServicesRecorder sharedServices,
											 SchedulerClock clock) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																				 {
																					 services.AddConstant(storageProvider);
																					 services.AddConstant(
																						 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																					 services.AddConstant(Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
																					 sharedServices.AddTo(services);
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

	private static ValueTask Send(IStateMachineDispatcher dispatcher, SessionId sessionId, string name) =>
		dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

	/// <summary>A storage that several hosts share: it does not give out what a state machine in another host keeps.</summary>
	private sealed class LockingStorage(StateMachinePersistenceTest.TestStorage inner) : IStorageProvider
	{
		private readonly ConcurrentDictionary<string, int> _opened = new();

		/// <summary>The partition of the state machine that is in memory of another host.</summary>
		public string? LockedPartition { get; set; }

		/// <summary>The key of the storages that cannot be read.</summary>
		public string? FailingKey { get; set; }

		/// <summary>The address of that host, when the storage tells it.</summary>
		public Uri? LockedBy { get; set; }

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			_opened.AddOrUpdate(key, addValue: 1, (_, count) => count + 1);

			if (key == FailingKey)
			{
				throw new InvalidOperationException("The storage cannot be read.");
			}

			return partition is not null && partition == LockedPartition
				? throw new StorageLockedException(message: "The storage is locked by another host.", LockedBy)
				: await inner.GetTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion

		/// <summary>How many times a storage with the key was asked for.</summary>
		public int Opened(string key) => _opened.TryGetValue(key, out var count) ? count : 0;
	}
}
