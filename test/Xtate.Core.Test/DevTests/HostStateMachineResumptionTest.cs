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
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.TransformArgs.DependencyInjection;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

[TestClass]
public class HostStateMachineResumptionTest
{
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStartResumesNestedStateMachineInvoke()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString("host-invoke-resumption-session");
		var stateMachinePartition = "sm-" + sessionId;

		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var stateMachine = new ScxmlStringStateMachine(
								   """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								     <state id="waiting">
								       <invoke id="child" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								             <state id="child-waiting">
								               <onentry><log label="child-waiting"/></onentry>
								               <transition event="complete" target="child-final"/>
								             </state>
								             <final id="child-final"/>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="go">
								         <send event="complete" target="#_child"/>
								       </transition>
								       <transition event="done.invoke.child" target="parent-final"/>
								     </state>
								     <final id="parent-final"/>
								   </scxml>
								   """)
							   {
								   SessionId = sessionId
							   };
			var result = await scopeManager.Start(stateMachine, SecurityContext.Standard);

			await labels.WaitFor(label: "child-waiting", count: 1);

			var persistedHost = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await persistedHost.Suspend();

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		Assert.IsTrue(storageProvider.ContainsPartition(stateMachinePartition));
		PersistedInvokeData persistedInvoke;

		await using (var invokeStorage = await storageProvider.GetTransactionalStorage(stateMachinePartition, key: "inv"))
		{
			var invokeBucket = new Bucket(invokeStorage);
			persistedInvoke = new PersistedInvokeData(invokeBucket.Nested(0).Nested(3));
			var hasSecondRecord = invokeBucket.Nested(1).TryGet(key: 0, out int secondOperation);
			Assert.IsFalse(hasSecondRecord, $"Unexpected second invoke record operation: {secondOperation}");
		}

		var suspendedInvokedPartition = "sm-" + SessionId.FromString(persistedInvoke.InvokeId.UniqueId.Value);
		Assert.IsTrue(storageProvider.ContainsPartition(suspendedInvokedPartition), $"Invoked state machine was not persisted in {suspendedInvokedPartition}.");

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
			await host.Start().AsTask().WaitAsync(timeout.Token);
			Assert.IsTrue(storageProvider.ContainsPartition(suspendedInvokedPartition), message: "Invoked state machine completed or was removed during restoration.");

			var stateMachines = await secondContainer.GetRequiredService<IStateMachineCollection>();
			await stateMachines.Dispatch(
				sessionId,
				new IncomingEvent(new EventEntity("go")) { Type = EventType.External },
				CancellationToken.None);

			await storageProvider.WaitForRemoval(stateMachinePartition);

			var invokedPartition = "sm-" + SessionId.FromString(persistedInvoke.InvokeId.UniqueId.Value);
			Assert.IsFalse(storageProvider.ContainsPartition(invokedPartition));
			await host.Stop();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task HostStartDispatchesDelayedEventThatBecameOverdueWhileStopped()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString("host-scheduled-event-session");
		var stateMachinePartition = "sm-" + sessionId;

		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var stateMachine = new ScxmlStringStateMachine(
								   """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								     <state id="waiting">
								       <onentry><send event="wake" delay="3600s"/><log label="scheduled"/></onentry>
								       <transition event="wake" target="fin"/>
								     </state>
								     <final id="fin"/>
								   </scxml>
								   """)
							   {
								   SessionId = sessionId
							   };
			var result = await scopeManager.Start(stateMachine, SecurityContext.Standard);

			await labels.WaitFor(label: "scheduled", count: 1);

			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
			await host.Stop();
		}

		// On the next start the scheduler observes a time past the persisted deadline.
		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, schedulerClockOffset: TimeSpan.FromHours(2)))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			await storageProvider.WaitForRemoval(stateMachinePartition);
			await host.Stop();
		}
	}

	[TestMethod]
	public async Task HostStartResumesStateMachinePreservedBySuspend()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString("host-resumption-session");
		var location = new Uri("https://example.test/state-machines/host-resumption.scxml");
		DataModelValue arguments = "host-resumption arguments";
		var stateMachinePartition = "sm-" + sessionId;

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var collection = await firstContainer.GetRequiredService<IStateMachineCollection>();
			var stateMachine = new ScxmlStringStateMachine(
								   """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								     <state id="before">
								       <transition event="step" target="after"/>
								     </state>
								     <state id="after">
								       <transition event="complete" target="fin"/>
								     </state>
								     <final id="fin"/>
								   </scxml>
								   """)
							   {
								   SessionId = sessionId,
								   Location = location,
								   Arguments = arguments
							   };
			var result = await scopeManager.Start(stateMachine, SecurityContext.Standard);

			await collection.Dispatch(
				sessionId,
				new IncomingEvent(new EventEntity("step")) { Type = EventType.External },
				CancellationToken.None);

			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		Assert.IsTrue(storageProvider.ContainsPartition(stateMachinePartition));

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();
			await collection.Dispatch(
				sessionId,
				new IncomingEvent(new EventEntity("complete")) { Type = EventType.External },
				CancellationToken.None);

			await storageProvider.WaitForRemoval(stateMachinePartition);
			await host.Stop();
		}
	}

	private static Container CreateContainer(
		IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels? labels = null, TimeSpan? schedulerClockOffset = null) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);

																			 if (labels is not null)
																			 {
																				 services.AddConstant<ILogController>(labels);
																			 }

																			 if (schedulerClockOffset is { } offset)
																			 {
																				 services.AddConstant(offset);
																				 services.AddSharedImplementation<ShiftedEventScheduler>(SharedWithin.Scope).For<IEventScheduler>();
																				 services.ForService<ITransactionalStorage, StorageType>()
																						 .UseArgValue(StorageType.StateMachineScheduledEvents).IfAncestor<ShiftedEventScheduler>();
																			 }
																		 });

	private sealed class ShiftedEventScheduler(TimeSpan clockOffset) : PersistentEventScheduler
	{
		protected override TimeSpan GetDelay(PersistedScheduledEvent scheduledEvent) => base.GetDelay(scheduledEvent) - clockOffset;
	}
}
