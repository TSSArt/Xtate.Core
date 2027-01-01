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
///     A host is suspended while machine A is in the middle of a macrostep that sends an event to machine B, which is idle
///     and already suspended. B does not take the event: it is refused, so A learns at once that it was not delivered
///     (error.communication) instead of losing it without a word.
/// </summary>
[TestClass]
public class SendToSuspendedMachineDefectTest
{
	private const string MachineA = """
									<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									  <state id="s">
									    <transition event="go">
									      <log label="busy" />
									      <send event="hello" target="#_scxml_send-to-suspended-b" />
									      <log label="sent" />
									    </transition>
									    <transition event="error.communication" target="refused" />
									    <transition event="error" target="failed" />
									  </state>
									  <final id="refused"><onentry><log label="a-refused" /></onentry></final>
									  <final id="failed"><onentry><log label="a-failed" /></onentry></final>
									</scxml>
									""";

	private const string MachineB = """
									<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									  <state id="s">
									    <transition event="hello"><log label="b-got-hello" /></transition>
									  </state>
									</scxml>
									""";

	/// <param name="invoked">
	///     Whether B was invoked by a machine of another tree than that of A: it is kept and refuses the event all the
	///     same.
	/// </param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventToAlreadySuspendedMachine_IsRefusedToTheSender(bool invoked)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionA = SessionId.FromString(@"send-to-suspended-a");
		var sessionB = SessionId.FromString(@"send-to-suspended-b");
		var rootOfB = invoked ? SessionId.FromString(@"send-to-suspended-root") : sessionB;
		var labels = new Labels();

		// A may send events to other sessions; B keeps no such permission, it only receives.
		var sender = SecurityContext.Create(SecurityContext.Standard.Permissions | SecurityPermissions.SendEventsToSessions);

		await using var container = CreateContainer(storageProvider, persistenceOptions, labels);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		if (invoked)
		{
			// The machine that invokes B is in memory.
			await (await container.GetRequiredService<StateMachineTreeCollection>()).Enter(rootOfB);
		}

		StateMachineClass machineB = invoked
			? new ScxmlStringInvokedStateMachine(MachineB)
			  {
				  SessionId = sessionB, ParentSessionId = rootOfB, RootSessionId = rootOfB, InvokeId = InvokeId.FromString(@"send-to-suspended-invoke"),
				  Type = new FullUri(@"http://www.w3.org/TR/scxml/")
			  }
			: new ScxmlStringStateMachine(MachineB) { SessionId = sessionB };
		var resultB = await scopeManager.Start(machineB, SecurityContext.Standard);
		var resultA = await scopeManager.Start(new ScxmlStringStateMachine(MachineA) { SessionId = sessionA }, sender);

		// A stays in the middle of its macrostep (its first log waits) while the host is suspended.
		labels.Hold(@"busy");
		await dispatcher.Dispatch(sessionA, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: @"busy", count: 1);

		var suspend = host.Suspend().AsTask();

		try
		{
			// B is idle: it is suspended before A is released.
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => resultB.GetResult().AsTask());
		}
		finally
		{
			labels.Release();
		}

		await suspend;
		await resultA.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"a-refused"), message: "A did not learn that its event was refused.");
		Assert.AreEqual(expected: 0, labels.Count(@"a-failed"));
		Assert.IsTrue(storageProvider.ContainsPartition("sm-" + rootOfB), message: "The storage of B was removed.");
	}

	/// <summary>
	///     The host does not tell a session that does not exist from one whose machine is kept and not in memory: the
	///     event is refused, it does not go to the dead letters without a word.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task EventToSessionWithNoMachineInMemory_IsRefused()
	{
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), persistenceOptions, new Labels());

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var incomingEvent = new IncomingEvent(new EventEntity(@"hello")) { Type = EventType.External };

		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => dispatcher.Dispatch(SessionId.FromString(@"send-to-nobody"), incomingEvent, CancellationToken.None).AsTask());
	}

	private static Container CreateContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);
																			 services.AddConstant<ILogController>(labels);
																		 });
}
