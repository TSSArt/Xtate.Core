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

using System.Collections;
using System.IO;
using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A host that suspends its trees on demand and provides no <see cref="IStateMachineDirectory" /> and no
///     <see cref="ISuspendedEventScheduler" />: it is its own (<see cref="LocalStateMachineDirectory" />,
///     <see cref="LocalSuspendedEventScheduler" />). What they know is in the storage of the host, so a host that starts
///     again over the same storage goes on where the one before stopped.
/// </summary>
[TestClass]
public class HostWithoutSharedServicesTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="wait">
								     <state id="wait">
								       <onentry>
								         <log label="entered" />
								         <send event="late" delay="3600s" />
								       </onentry>
								       <transition event="late"><log label="late" /></transition>
								       <transition event="busy"><log label="busy" /></transition>
								       <transition event="ping"><log label="ping" /></transition>
								     </state>
								   </scxml>
								   """;

	private const string WithTwoDelayedEvents = """
												<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="wait">
												  <state id="wait">
												    <onentry>
												      <log label="entered" />
												      <send id="late-send" event="late" delay="3600s" />
												      <send event="later" delay="7200s" />
												    </onentry>
												    <transition event="stop"><cancel sendid="late-send" /><log label="stopped" /></transition>
												    <transition event="late"><log label="late" /></transition>
												    <transition event="later"><log label="later" /></transition>
												    <transition event="ping"><log label="ping" /></transition>
												  </state>
												</scxml>
												""";

	private const string ParentWithChild = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
										     <state id="p">
										       <onentry><send event="later" delay="7200s" /></onentry>
										       <invoke id="c" type="scxml">
										         <content>
										           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										             <state id="s">
										               <onentry>
										                 <log label="child" />
										                 <send event="late" delay="3600s" />
										               </onentry>
										               <transition event="late"><log label="late" /></transition>
										               <transition event="end" target="f" />
										             </state>
										             <final id="f" />
										           </scxml>
										         </content>
										       </invoke>
										       <transition event="end"><send event="end" target="#_c" /></transition>
										       <transition event="done.invoke.c"><log label="childDone" /></transition>
										       <transition event="later"><log label="later" /></transition>
										     </state>
										   </scxml>
										   """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventForSuspendedStateMachine_ResumesIt()
	{
		var sessionId = SessionId.FromString(@"local-services-event");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, clock);
		var scopeManager = await StartHost(container);

		await StartAndLetSuspend(container, scopeManager, clock, sessionId);

		await Send(container, sessionId, name: @"ping");
		await labels.WaitFor(label: @"ping", count: 1);

		Assert.AreEqual(expected: 1, labels.Count(@"entered"));

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventOfSuspendedStateMachine_IsSentWhenItsTimeHasCome()
	{
		var sessionId = SessionId.FromString(@"local-services-delayed");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, clock);
		var scopeManager = await StartHost(container);

		await StartAndLetSuspend(container, scopeManager, clock, sessionId);

		Assert.AreEqual(expected: 0, labels.Count(@"late"));

		// The scheduler keeps the event: when its hour has passed, the machine is resumed and gets it.
		await AdvanceBy(clock, TimeSpan.FromHours(1), labels.WaitFor(label: @"late", count: 1));

		Assert.AreEqual(expected: 1, labels.Count(@"late"));
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventOfTreeThatWasToldToSuspend_IsSentWhenItsTimeHasCome()
	{
		var sessionId = SessionId.FromString(@"local-services-told-to-suspend");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, clock);
		var scopeManager = await StartHost(container);
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 1);

		// The tree is suspended because it is asked to, not for having nothing to do: its delayed event is kept all the same.
		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());

		await AdvanceBy(clock, TimeSpan.FromHours(1), labels.WaitFor(label: @"late", count: 1));

		Assert.AreEqual(expected: 1, labels.Count(@"late"));
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStartedAgain_KnowsTheSuspendedStateMachineAndResumesItOnlyForAnEvent()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-restart");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartAndLetSuspend(container, await StartHost(container), clock, sessionId);
		}

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartHost(container);

			// A tree that was suspended for having nothing to do is not resumed with the host.
			Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));

			await Send(container, sessionId, name: @"ping");
			await labels.WaitFor(label: @"ping", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStartedAgain_SendsTheDelayedEventItKept()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-restart-delayed");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartAndLetSuspend(container, await StartHost(container), clock, sessionId);
		}

		// The time of the event comes while no host runs.
		clock.Advance(TimeSpan.FromHours(2));

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartHost(container);
			await labels.WaitFor(label: @"late", count: 1);

			// The machine that was resumed is the machine of the host: an event from outside reaches it.
			await Send(container, sessionId, name: @"ping");
			await labels.WaitFor(label: @"ping", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(@"late"));
			Assert.AreEqual(expected: 1, labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task TreeSuspendedWithTheHostWhileItHadWork_IsResumedWhenTheHostStartsAgain()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-not-idle");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			var scopeManager = await StartHost(container);
			var host = await container.GetRequiredService<IPersistedStateMachineHost>();

			var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
			await labels.WaitFor(label: @"entered", count: 1);

			// The machine is in the middle of an event when the next one comes and the host is suspended.
			labels.Hold(@"busy");
			await Send(container, sessionId, name: @"busy");
			await labels.WaitFor(label: @"busy", count: 1);
			await Send(container, sessionId, name: @"ping");

			var suspend = host.Suspend().AsTask();

			labels.Release();
			await suspend;

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());
		}

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			// Nobody asks for the machine: the host resumes it, and it finds the event it did not handle.
			await StartHost(container);
			await labels.WaitFor(label: @"ping", count: 1);

			// The machine that was resumed is the machine of the host: an event from outside reaches it.
			await Send(container, sessionId, name: @"busy");
			await labels.WaitFor(label: @"busy", count: 2);

			Assert.AreEqual(expected: 1, labels.Count(@"ping"));
			Assert.AreEqual(expected: 1, labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task UnfinishedTreeThatCannotBeResumed_DoesNotHoldUpTheNextOne()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-after-unknown");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			var scopeManager = await StartHost(container);
			var host = await container.GetRequiredService<IPersistedStateMachineHost>();

			var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
			await labels.WaitFor(label: @"entered", count: 1);

			labels.Hold(@"busy");
			await Send(container, sessionId, name: @"busy");
			await labels.WaitFor(label: @"busy", count: 1);
			await Send(container, sessionId, name: @"ping");

			var suspend = host.Suspend().AsTask();

			labels.Release();
			await suspend;

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());
		}

		// The directory names a tree first that nothing was kept for: its resume fails, and the next tree is resumed all the same.
		await using (var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											  {
																												  AddServices(services, storageProvider, labels, clock);
																												  services.AddSharedDecorator<IStateMachineDirectory>(
																													  SharedWithin.Container, static (_, directory) => new UnknownTreeFirst(directory));
																											  }))
		{
			await StartHost(container);
			await labels.WaitFor(label: @"ping", count: 1);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	/// <summary>
	///     The host resumes only so many unfinished trees at a time and does not wait for that at its start. It is stopped
	///     while that many are being resumed: the next one stays suspended, for the host that starts next.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task UnfinishedTreeThatIsNotResumedYetWhenTheHostStops_StaysSuspended()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-stopped-before-resume");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await LeaveUnfinished(storageProvider, sessionId, labels, clock);

		// The directory names as many trees first as are resumed at a time, and holds their resumes up until the host is stopped.
		var resume = new HeldResume(OnDemandStateMachineScopeManager.MaxResumesAtStart);

		await using (var container = CreateContainer(storageProvider, labels, clock, resume))
		{
			await StartHost(container);
			await resume.Reached.Task;

			// The stop waits for the trees that are being resumed, not for those after them.
			var stop = (await container.GetRequiredService<IPersistedStateMachineHost>()).Stop().AsTask();

			resume.Released.SetResult();
			await stop;
			await resume.AllTreesTaken.Task;

			Assert.IsNull((await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));
		}
	}

	/// <summary>A tree whose resume does not end, as with a storage that does not answer, holds up no other tree.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ResumeOfOneTreeHangsAtTheStart_NextTreeIsResumed()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-resumed-beside-a-hanging-one");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await LeaveUnfinished(storageProvider, sessionId, labels, clock);

		var resume = new HeldResume(1);

		await using (var container = CreateContainer(storageProvider, labels, clock, resume))
		{
			await StartHost(container);
			await resume.Reached.Task;

			// The next tree is brought back while the first one is still held up.
			Assert.AreEqual(sessionId, await resume.NextTreeClaimed.Task);

			resume.Released.SetResult();
			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	/// <summary>
	///     A host starts the machine and is suspended while an event is in its queue: the next host resumes it at its
	///     start.
	/// </summary>
	private static async Task LeaveUnfinished(IStorageProvider storageProvider,
											  SessionId sessionId,
											  Labels labels,
											  SchedulerClock clock)
	{
		await using var container = CreateContainer(storageProvider, labels, clock);

		var scopeManager = await StartHost(container);
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();

		var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 1);

		labels.Hold(@"busy");
		await Send(container, sessionId, name: @"busy");
		await labels.WaitFor(label: @"busy", count: 1);
		await Send(container, sessionId, name: @"ping");

		var suspend = host.Suspend().AsTask();

		labels.Release();
		await suspend;

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task KeptEventThatItsStateMachineCancels_IsNotSent(bool hostStartedAgain)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-cancel-" + hostStartedAgain);
		var labels = new Labels();
		var clock = new SchedulerClock();

		var container = CreateContainer(storageProvider, labels, clock);

		try
		{
			await StartAndLetSuspend(container, await StartHost(container), clock, sessionId, WithTwoDelayedEvents);

			// The machine is resumed and cancels the event the scheduler keeps for it.
			await Send(container, sessionId, name: @"stop");
			await labels.WaitFor(label: @"stopped", count: 1);
			await LetSuspend(container, clock, sessionId);

			if (hostStartedAgain)
			{
				await container.DisposeAsync();
				container = CreateContainer(storageProvider, labels, clock);
				await StartHost(container);
			}

			// The scheduler waits for the time of one event only: the one that was not cancelled, an hour after the other.
			Assert.AreEqual(expected: 1, clock.PendingTimers);

			await AdvanceBy(clock, TimeSpan.FromHours(2), labels.WaitFor(label: @"later", count: 1));

			Assert.AreEqual(expected: 0, labels.Count(@"late"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
		finally
		{
			await container.DisposeAsync();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventOfInvokedStateMachine_IsSentWhenItsTimeHasCome()
	{
		var sessionId = SessionId.FromString(@"local-services-invoked");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, clock);

		await StartAndLetSuspend(container, await StartHost(container), clock, sessionId, ParentWithChild);

		// The host resumes the tree of the root and gives the event to the invoked machine that sent it.
		await AdvanceBy(clock, TimeSpan.FromHours(1), labels.WaitFor(label: @"late", count: 1));

		Assert.AreEqual(expected: 1, labels.Count(@"late"));
		Assert.AreEqual(expected: 1, labels.Count(@"child"));

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task KeptEventOfInvokedStateMachineThatEnded_IsDropped(bool hostStartedAgain)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-invoked-ended-" + hostStartedAgain);
		var labels = new Labels();
		var clock = new SchedulerClock();

		var container = CreateContainer(storageProvider, labels, clock);

		try
		{
			await StartAndLetSuspend(container, await StartHost(container), clock, sessionId, ParentWithChild);

			// The tree is resumed, and the invoked machine ends with its delayed event still kept.
			await Send(container, sessionId, name: @"end");
			await labels.WaitFor(label: @"childDone", count: 1);
			await LetSuspend(container, clock, sessionId);

			if (hostStartedAgain)
			{
				await container.DisposeAsync();
				container = CreateContainer(storageProvider, labels, clock);
				await StartHost(container);
			}

			// The scheduler waits for the time of one event only: the event of the root.
			Assert.AreEqual(expected: 1, clock.PendingTimers);

			await AdvanceBy(clock, TimeSpan.FromHours(2), labels.WaitFor(label: @"later", count: 1));

			Assert.AreEqual(expected: 0, labels.Count(@"late"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
		finally
		{
			await container.DisposeAsync();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task KeptEventOfInvokedStateMachineThatEndedWhileItsEventsCouldNotBeDropped_IsDroppedWhenDue()
	{
		var storageProvider = new FailingStorage(new StateMachinePersistenceTest.TestStorage());
		var sessionId = SessionId.FromString(@"local-services-invoked-ended-drop-fails");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using var container = CreateContainer(storageProvider, labels, clock);

		await StartAndLetSuspend(container, await StartHost(container), clock, sessionId, ParentWithChild);

		// The invoked machine ends, and the scheduler cannot write down that its delayed event is dropped.
		var dropFailed = storageProvider.FailNextCheckPointOfSuspendedEvents();
		await Send(container, sessionId, name: @"end");
		await labels.WaitFor(label: @"childDone", count: 1);
		await dropFailed;
		await LetSuspend(container, clock, sessionId);

		await AdvanceBy(clock, TimeSpan.FromHours(2), labels.WaitFor(label: @"later", count: 1));

		await LetSuspend(container, clock, sessionId);

		// The event of the machine that ended is not sent, and nothing waits to send it again.
		Assert.AreEqual(expected: 0, labels.Count(@"late"));
		Assert.AreEqual(expected: 0, clock.PendingTimers);

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StorageOfDirectoryFailsWhenStateMachineEnded_DirectoryTriesAgainUntilItKnows()
	{
		var rootSessionId = SessionId.FromString(@"local-services-directory-storage-fails");
		var storageProvider = new FailingStorage(new StateMachinePersistenceTest.TestStorage());
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, new Labels(), clock))
		{
			var directory = await container.GetRequiredService<IStateMachineDirectory>();
			await directory.Claim(rootSessionId, rootSessionId);

			var writeFailed = storageProvider.FailNextCheckPointOfDirectory();
			var ended = directory.MachineEnded(rootSessionId).AsTask();
			await writeFailed;

			// The machine ended: the call does not fail for a storage that fails once, it writes it down again.
			await clock.AdvanceUntil(ended, TimeSpan.FromSeconds(1));

			Assert.IsNull(await directory.FindRoot(rootSessionId));
		}

		await using (var container = CreateContainer(storageProvider, new Labels(), clock))
		{
			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsNull(await directory.FindRoot(rootSessionId));
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task TreeTheDirectoryKnowsWhoseStorageIsGone_IsForgottenWhenAnEventWouldResumeIt()
	{
		var rootSessionId = SessionId.FromString(@"local-services-storage-gone");
		var childSessionId = SessionId.FromString(@"local-services-storage-gone-child");
		var storageProvider = new FailingStorage(new StateMachinePersistenceTest.TestStorage());

		await using var container = CreateContainer(storageProvider, new Labels(), new SchedulerClock());
		await StartHost(container);

		// The host stopped after the storage of the tree was removed and before the directory knew that the tree ended.
		var directory = await container.GetRequiredService<IStateMachineDirectory>();
		await directory.Claim(rootSessionId, rootSessionId);
		await directory.Claim(rootSessionId, childSessionId);
		await directory.TreeSuspended(rootSessionId, [rootSessionId], idle: true);

		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		await Assert.ThrowsExactlyAsync<PersistenceException>(() => dispatcher.Dispatch(
																				  childSessionId, new IncomingEvent(new EventEntity("event")) { Type = EventType.External }, CancellationToken.None)
																			  .AsTask());

		// Nothing is kept of the tree: no event resumes it again.
		Assert.IsNull(await directory.FindRoot(childSessionId));
		Assert.IsNull(await directory.FindRoot(rootSessionId));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StorageOfStateMachineFailsWhenItsKeptEventIsDue_HostStartedNextSendsTheEvent()
	{
		var sessionId = SessionId.FromString(@"local-services-machine-storage-fails");
		var storageProvider = new FailingStorage(new StateMachinePersistenceTest.TestStorage());
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartAndLetSuspend(container, await StartHost(container), clock, sessionId);

			// The time of the event comes, and the machine that has to send it cannot be resumed.
			var openFailed = storageProvider.FailNextOpen(@"sm-" + sessionId);
			await AdvanceBy(clock, TimeSpan.FromHours(1), openFailed);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		Assert.AreEqual(expected: 0, labels.Count(@"late"));

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartHost(container);
			await labels.WaitFor(label: @"late", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(@"entered"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StorageOfSuspendedEventsFailsWhenTwoEventsAreHandedOver_EachEventIsSentOnce()
	{
		var sessionId = SessionId.FromString(@"local-services-host-storage-fails");
		var storageProvider = new FailingStorage(new StateMachinePersistenceTest.TestStorage());
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			var scopeManager = await StartHost(container);

			await scopeManager.Start(new ScxmlStringStateMachine(WithTwoDelayedEvents) { SessionId = sessionId }, SecurityContext.Standard);
			await labels.WaitFor(label: @"entered", count: 1);

			// The scheduler cannot write down the events of the idle machine: none of them is kept twice afterwards.
			await clock.AdvanceUntil(storageProvider.FailNextCheckPointOfSuspendedEvents(), IdleTimeout);
			await AdvanceBy(clock, TimeSpan.FromHours(1), labels.WaitFor(label: @"late", count: 1));
			await AdvanceBy(clock, TimeSpan.FromHours(1), labels.WaitFor(label: @"later", count: 1));

			Assert.AreEqual(expected: 1, labels.Count(@"late"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartHost(container);

			await Send(container, sessionId, name: @"ping");
			await labels.WaitFor(label: @"ping", count: 1);
			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();

			Assert.AreEqual(expected: 1, labels.Count(@"late"));
			Assert.AreEqual(expected: 1, labels.Count(@"later"));
		}
	}

	/// <summary>
	///     Lets the time pass at once, and then as much as it takes until <paramref name="task" /> completed: an event that
	///     its machine does not take yet is tried again each second. The time never jumps over the idle time of a tree that
	///     was just resumed, which would hand over the event it got.
	/// </summary>
	private static async Task AdvanceBy(SchedulerClock clock, TimeSpan elapsed, Task task)
	{
		clock.Advance(elapsed);

		await clock.AdvanceUntil(task, TimeSpan.FromSeconds(1));
	}

	/// <summary>Lets the idle time of a tree in memory pass: it is suspended.</summary>
	private static async Task LetSuspend(Container container, SchedulerClock clock, SessionId sessionId)
	{
		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		await clock.AdvanceUntil(tree.Ended, IdleTimeout);
	}

	/// <summary>Starts the machine and lets its idle time pass: it is suspended, and its delayed event is with the scheduler.</summary>
	private static async Task StartAndLetSuspend(Container container,
												 IStateMachineScopeManager scopeManager,
												 SchedulerClock clock,
												 SessionId sessionId,
												 string scxml = Machine)
	{
		var stay = await scopeManager.Start(new ScxmlStringStateMachine(scxml) { SessionId = sessionId }, SecurityContext.Standard);
		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		var result = stay.GetResult().AsTask();

		await clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);
		await tree.Ended;
	}

	private static async Task Send(Container container, SessionId sessionId, string name)
	{
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
	}

	private static async Task<IStateMachineScopeManager> StartHost(Container container)
	{
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		return await container.GetRequiredService<IStateMachineScopeManager>();
	}

	/// <summary>
	///     What the previous host left is resumed by the scope manager of the host, the one that also starts the state
	///     machines: there is no second one that knows nothing of their trees.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[DataRow(false, DisplayName = "tree that had work")]
	[DataRow(true, DisplayName = "event that became due")]
	[Timeout(30000)]
	public async Task HostThatResumesAtStart_HasOneScopeManager(bool eventIsDue)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-one-manager");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			var scopeManager = await StartHost(container);
			var host = await container.GetRequiredService<IPersistedStateMachineHost>();

			if (eventIsDue)
			{
				await StartAndLetSuspend(container, scopeManager, clock, sessionId);
				await host.Suspend();
				clock.Advance(TimeSpan.FromHours(2));
			}
			else
			{
				await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
				await labels.WaitFor(label: @"entered", count: 1);
				labels.Hold(@"busy");
				await Send(container, sessionId, name: @"busy");
				await labels.WaitFor(label: @"busy", count: 1);
				await Send(container, sessionId, name: @"ping");

				var suspend = host.Suspend().AsTask();

				labels.Release();
				await suspend;
			}
		}

		var created = new StrongBox<int>();

		await using (var container = CreateContainer(storageProvider, labels, clock, created))
		{
			await StartHost(container);
			await labels.WaitFor(eventIsDue ? @"late" : @"ping", count: 1);

			Assert.AreEqual(expected: 1, created.Value);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	/// <summary>
	///     The delivery of events is made first and makes the scope manager it stands on, with every log record written:
	///     nothing
	///     the manager is made of asks for the delivery again.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventIsDeliveredBeforeAnythingElseIsAskedFor_OneScopeManagerResumesItsStateMachine()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString(@"local-services-delivery-first");
		var labels = new Labels();
		var clock = new SchedulerClock();

		await using (var container = CreateContainer(storageProvider, labels, clock))
		{
			await StartAndLetSuspend(container, await StartHost(container), clock, sessionId);
			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}

		var created = new StrongBox<int>();

		await using (var container = CreateContainer(storageProvider, labels, clock, created))
		{
			await Send(container, sessionId, name: @"ping");
			await labels.WaitFor(label: @"ping", count: 1);

			Assert.AreEqual(expected: 1, created.Value);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	private static Container CreateContainer(IStorageProvider storageProvider,
											 Labels labels,
											 SchedulerClock clock,
											 StrongBox<int> createdScopeManagers) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																				 {
																					 AddServices(services, storageProvider, labels, clock);
																					 services.AddConstant(createdScopeManagers);
																					 services.AddConstant<ILogProvider>(new EveryRecord());
																					 services.AddSharedImplementation<CountedScopeManager>(SharedWithin.Container)
																							 .For<IOnDemandStateMachineScopeManager>()
																							 .For<IPersistedStateMachineScopeManager>()
																							 .For<IStateMachineScopeManager>();
																				 });

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels, SchedulerClock clock) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																					 AddServices(services, storageProvider, labels, clock));

	/// <summary>A host whose directory names trees first whose resume it holds up.</summary>
	private static Container CreateContainer(IStorageProvider storageProvider,
											 Labels labels,
											 SchedulerClock clock,
											 HeldResume resume) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																				 {
																					 AddServices(services, storageProvider, labels, clock);
																					 services.AddSharedDecorator<IStateMachineDirectory>(
																						 SharedWithin.Container, (_, directory) => new HeldTreesFirst(directory, resume));
																				 });

	private static void AddServices(IServiceCollection services,
									IStorageProvider storageProvider,
									Labels labels,
									SchedulerClock clock)
	{
		services.AddConstant(storageProvider);
		services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
		services.AddConstant(Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
		services.AddConstant<ILogController>(labels);
		services.AddConstant<TimeProvider>(clock);
	}

	private sealed class UnknownTreeFirst(IStateMachineDirectory directory) : IStateMachineDirectory
	{
	#region Interface IStateMachineDirectory

		public async ValueTask<IReadOnlyList<SessionId>> GetUnfinishedTrees() => [SessionId.FromString(@"never-kept-root"), .. await directory.GetUnfinishedTrees()];

		public ValueTask Claim(SessionId rootSessionId, SessionId sessionId) => directory.Claim(rootSessionId, sessionId);

		public ValueTask<SessionId?> FindRoot(SessionId sessionId) => directory.FindRoot(sessionId);

		public ValueTask MachineEnded(SessionId sessionId) => directory.MachineEnded(sessionId);

		public ValueTask ResumeFailed(SessionId rootSessionId) => directory.ResumeFailed(rootSessionId);

		public ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle) => directory.TreeSuspended(rootSessionId, sessionIds, idle);

	#endregion
	}

	/// <summary>Where the resume of the unfinished trees is, and what lets it go on.</summary>
	private sealed class HeldResume(int count)
	{
		private int _waiting;

		/// <summary>How many trees are held up.</summary>
		public int Count => count;

		/// <summary>The resume of every held tree waits.</summary>
		public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>No tree is taken from the list any more: every one was, or the resume was given up.</summary>
		public TaskCompletionSource AllTreesTaken { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>The first tree that is not held up is in memory again: its root was claimed.</summary>
		public TaskCompletionSource<SessionId> NextTreeClaimed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>The resume of one held tree waits until it is released.</summary>
		public Task Wait()
		{
			if (Interlocked.Increment(ref _waiting) == count)
			{
				Reached.SetResult();
			}

			return Released.Task;
		}
	}

	/// <summary>
	///     Names trees first that nothing was kept for: the scope manager tells that they ended, and is held up there until
	///     <see cref="HeldResume.Released" />.
	/// </summary>
	private sealed class HeldTreesFirst(IStateMachineDirectory directory, HeldResume resume) : IStateMachineDirectory
	{
		private readonly SessionId[] _neverKept = [.. from number in Enumerable.Range(start: 0, resume.Count) select SessionId.FromString(@"never-kept-root-" + number)];

	#region Interface IStateMachineDirectory

		public async ValueTask<IReadOnlyList<SessionId>> GetUnfinishedTrees() => new Trees([.. _neverKept, .. await directory.GetUnfinishedTrees()], resume);

		public async ValueTask Claim(SessionId rootSessionId, SessionId sessionId)
		{
			await directory.Claim(rootSessionId, sessionId);

			resume.NextTreeClaimed.TrySetResult(rootSessionId);
		}

		public ValueTask<SessionId?> FindRoot(SessionId sessionId) => directory.FindRoot(sessionId);

		public async ValueTask MachineEnded(SessionId sessionId)
		{
			if (_neverKept.Contains(sessionId))
			{
				await resume.Wait();
			}

			await directory.MachineEnded(sessionId);
		}

		public ValueTask ResumeFailed(SessionId rootSessionId) => directory.ResumeFailed(rootSessionId);

		public ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle) => directory.TreeSuspended(rootSessionId, sessionIds, idle);

	#endregion

		private sealed class Trees(IReadOnlyList<SessionId> trees, HeldResume resume) : IReadOnlyList<SessionId>
		{
		#region Interface IEnumerable

			IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		#endregion

		#region Interface IEnumerable<SessionId>

			public IEnumerator<SessionId> GetEnumerator()
			{
				try
				{
					foreach (var tree in trees)
					{
						yield return tree;
					}
				}
				finally
				{
					resume.AllTreesTaken.TrySetResult();
				}
			}

		#endregion

		#region Interface IReadOnlyCollection<SessionId>

			public int Count => trees.Count;

		#endregion

		#region Interface IReadOnlyList<SessionId>

			public SessionId this[int index] => trees[index];

		#endregion
		}
	}

	private sealed class CountedScopeManager : OnDemandStateMachineScopeManager
	{
		public required StrongBox<int> Created
		{
			[SetByIoC] init => Interlocked.Increment(ref value.Value);
		}
	}

	/// <summary>Takes every record and reads its parameters: what adds them to a record is asked for them.</summary>
	private sealed class EveryRecord : ILogProvider
	{
	#region Interface ILogProvider

		public bool IsEnabled(Type source, Level level) => true;

		public ValueTask Write(Type source,
							   Level level,
							   int eventId,
							   string? message,
							   IEnumerable<LoggingParameter>? parameters = null)
		{
			_ = parameters?.Count();

			return default;
		}

	#endregion
	}

	/// <summary>A storage that fails once where a test asks it to, like a transient I/O error.</summary>
	private sealed class FailingStorage(IStorageProvider inner) : IStorageProvider
	{
		private TaskCompletionSource? _checkPointOfDirectoryFails;

		private TaskCompletionSource? _checkPointOfSuspendedEventsFails;

		private TaskCompletionSource? _openFails;

		private string? _openFailsIn;

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string key)
		{
			if (partition == _openFailsIn && Interlocked.Exchange(ref _openFails, value: null) is { } openFails)
			{
				openFails.SetResult();

				throw new IOException(@"Transient storage failure.");
			}

			var storage = await inner.GetTransactionalStorage(partition, key);

			return (partition, key) switch
				   {
					   (@"host", @"sev") => new HostStorage(() => Interlocked.Exchange(ref _checkPointOfSuspendedEventsFails, value: null), storage),
					   (@"host", @"dir") => new HostStorage(() => Interlocked.Exchange(ref _checkPointOfDirectoryFails, value: null), storage),
					   _                 => storage
				   };
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string key) => inner.RemoveTransactionalStorage(partition, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition) => inner.RemoveAllTransactionalStorage(partition);

	#endregion

		/// <summary>The next storage opened in the partition is not opened. The task completes when that happened.</summary>
		public Task FailNextOpen(string partition)
		{
			var openFails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			_openFailsIn = partition;
			Volatile.Write(ref _openFails, openFails);

			return openFails.Task;
		}

		/// <summary>
		///     The next check point of the storage of the suspended events is not written. The task completes when that
		///     happened.
		/// </summary>
		public Task FailNextCheckPointOfSuspendedEvents() => FailNextCheckPoint(ref _checkPointOfSuspendedEventsFails);

		/// <summary>The next check point of the storage of the directory is not written. The task completes when that happened.</summary>
		public Task FailNextCheckPointOfDirectory() => FailNextCheckPoint(ref _checkPointOfDirectoryFails);

		private static Task FailNextCheckPoint(ref TaskCompletionSource? checkPointFails)
		{
			var fails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			Volatile.Write(ref checkPointFails, fails);

			return fails.Task;
		}

		/// <summary>A storage of the host whose check point fails when <paramref name="takeFailure" /> gives a failure.</summary>
		private sealed class HostStorage(Func<TaskCompletionSource?> takeFailure, ITransactionalStorage inner) : ITransactionalStorage
		{
		#region Interface IAsyncDisposable

			public ValueTask DisposeAsync() => inner.DisposeAsync();

		#endregion

		#region Interface IDisposable

			public void Dispose() => inner.Dispose();

		#endregion

		#region Interface IStorage

			public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => inner.Get(key);

			public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => inner.Set(key, value);

			public void Remove(ReadOnlySpan<byte> key) => inner.Remove(key);

			public void RemoveAll(ReadOnlySpan<byte> prefix) => inner.RemoveAll(prefix);

		#endregion

		#region Interface ITransactionalStorage

			public ValueTask CheckPoint(int level)
			{
				if (takeFailure() is { } checkPointFails)
				{
					checkPointFails.SetResult();

					throw new IOException(@"Transient storage failure.");
				}

				return inner.CheckPoint(level);
			}

			public ValueTask Shrink() => inner.Shrink();

		#endregion
		}
	}
}
