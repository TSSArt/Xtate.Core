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

/// <summary>A machine that is suspended and resumed goes on as it would have without the suspend.</summary>
[TestClass]
public class ResumedMachineDefectTest
{
	private const string HistoryMachine = """
										  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										    <state id="s" initial="c1">
										      <history id="h" type="shallow"><transition target="c1" /></history>
										      <state id="c1">
										        <onentry><log label="c1" /></onentry>
										        <transition event="next" target="c2" />
										      </state>
										      <state id="c2">
										        <onentry><log label="c2" /></onentry>
										        <transition event="leave" target="out" />
										        <transition event="finish" target="fin" />
										      </state>
										    </state>
										    <state id="out">
										      <onentry><log label="out" /></onentry>
										      <transition event="back" target="h" />
										    </state>
										    <final id="fin"><onentry><log label="fin" /></onentry></final>
										  </scxml>
										  """;

	private const string FinalizeMachine = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
										     <state id="a">
										       <onentry><log label="a" /></onentry>
										       <invoke id="c" type="scxml">
										         <content>
										           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
										             <state id="w">
										               <transition event="ping"><send event="pong" target="#_parent" /></transition>
										             </state>
										           </scxml>
										         </content>
										         <finalize><log label="finalized" /></finalize>
										       </invoke>
										       <transition event="go"><send event="ping" target="#_c" /></transition>
										       <transition event="pong" target="fin" />
										       <transition event="error" target="failed" />
										     </state>
										     <final id="fin"><onentry><log label="fin" /></onentry></final>
										     <final id="failed"><onentry><log label="failed" /></onentry></final>
										   </scxml>
										   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	[Ignore("StateMachineInterpreter.ExitStates keys the history by history.Id, an identifier node that has no IDocumentId, so KeyListPersistingController.OnChanged throws InvalidCastException and a persisted machine dies when it leaves a state that has a history")]
	public async Task HistoryIsRestoredToTheStateItRecorded()
	{
		var labels = new Labels();
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString("resumed-history");

		await using (var firstContainer = CreateContainer(storageProvider, labels))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var collection = await firstContainer.GetRequiredService<IStateMachineCollection>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(HistoryMachine) { SessionId = sessionId }, SecurityContext.Standard);

			await Send(collection, sessionId, name: "next");
			await labels.WaitFor(label: "c2", count: 1);
			await Send(collection, sessionId, name: "leave");
			await labels.WaitFor(label: "out", count: 1);

			await Suspend(firstContainer, result);
		}

		await using (var secondContainer = CreateContainer(storageProvider, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			await Send(collection, sessionId, name: "back");
			await labels.WaitFor(label: "c2", count: 2);
			await Send(collection, sessionId, name: "finish");
			await labels.WaitFor(label: "fin", count: 1);

			Assert.AreEqual(expected: 1, labels.Count("c1"));

			await host.Stop();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	[Ignore("StateMachineReader.RestoreFinalize reads the actions of a finalize under Key.Parameters, but PersistedFinalizeNode stores them under Key.Action: after a resume the finalize of an invoke is empty and does nothing")]
	public async Task FinalizeOfAnInvokeRunsAfterTheResume()
	{
		var labels = new Labels();
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var sessionId = SessionId.FromString("resumed-finalize");

		await using (var firstContainer = CreateContainer(storageProvider, labels))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(FinalizeMachine) { SessionId = sessionId }, SecurityContext.Standard);

			await labels.WaitFor(label: "a", count: 1);

			await Suspend(firstContainer, result);
		}

		await using (var secondContainer = CreateContainer(storageProvider, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			await Send(collection, sessionId, name: "go");
			await labels.WaitFor(label: "fin", count: 1);

			Assert.AreEqual(expected: 1, labels.Count("finalized"));
			Assert.AreEqual(expected: 0, labels.Count("failed"));

			await host.Stop();
		}
	}

	private static async Task Suspend(Container container, StateMachineResult result)
	{
		var suspendControl = await container.GetRequiredService<IHostSuspendControl>();
		suspendControl.Suspend();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
	}

	private static ValueTask Send(IStateMachineCollection collection, SessionId sessionId, string name) =>
		collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels)
	{
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);

		return Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																				{
																					services.AddConstant(storageProvider);
																					services.AddConstant(persistenceOptions);
																					services.AddConstant<ILogController>(labels);
																				});
	}
}
