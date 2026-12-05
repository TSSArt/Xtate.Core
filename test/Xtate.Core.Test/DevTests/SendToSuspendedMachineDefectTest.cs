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
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A host is suspended while machine A is in the middle of a macrostep that sends an event to machine B, which is idle
///     and already suspended. The event queue of B is closed by its suspend, so the send fails for A: A takes its error
///     transition and ends (its storage is removed), and the event never reaches B.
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
									    <transition event="error" target="failed" />
									  </state>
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

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[Ignore(
		"An event sent to a machine that the suspend has already closed fails the sender: PersistentChannel.WriteAsync throws ChannelClosedException, the sender gets error.communication, takes its error transition and ends, and the event is lost instead of being kept for the resume.")]
	public async Task EventToAlreadySuspendedMachine_IsKeptAndSenderIsNotFailed()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionA = SessionId.FromString(@"send-to-suspended-a");
		var sessionB = SessionId.FromString(@"send-to-suspended-b");
		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var collection = await firstContainer.GetRequiredService<IStateMachineCollection>();
			var resultB = await scopeManager.Start(new ScxmlStringStateMachine(MachineB) { SessionId = sessionB }, SecurityContext.Standard);
			await scopeManager.Start(new ScxmlStringStateMachine(MachineA) { SessionId = sessionA }, SecurityContext.Standard);

			// A stays in the middle of its macrostep (its first log waits) while the host is suspended.
			labels.Hold(@"busy");
			await collection.Dispatch(sessionA, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);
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

			Assert.AreEqual(expected: 0, labels.Count(@"a-failed"), message: "A was failed by the send to the suspended B.");
			Assert.IsTrue(storageProvider.ContainsPartition("sm-" + sessionA), message: "The storage of A was removed.");
		}

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			await labels.WaitFor(label: @"b-got-hello", count: 1);

			await host.Stop();
		}
	}

	private static Container CreateContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);
																			 services.AddConstant<ILogController>(labels);
																		 });
}
