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
///     A host is suspended while an invoked child machine is in the middle of a macrostep. The parent suspends first and
///     disposes its invoke; that destroyed the child (and removed its persisted state) instead of letting it suspend
///     itself,
///     so the suspend of the host failed with "State Machine has been destroyed" and the child could not be resumed.
/// </summary>
[TestClass]
public class SuspendWhileChildIsBusyTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
								     <state id="p">
								       <invoke id="c" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
								             <state id="s1">
								               <transition event="work" target="s2"><log label="busy" /></transition>
								               <transition event="last" target="f"><log label="last" /></transition>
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
								       <transition event="end"><send event="last" target="#_c" /></transition>
								       <transition event="done.invoke.c" target="fin" />
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ChildBusyAtTheSuspend_SuspendsItselfAndIsResumed()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"suspend-while-child-is-busy");
		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var dispatcher = await firstContainer.GetRequiredService<IStateMachineDispatcher>();
			var parent = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

			// The child takes "work" and stays in the middle of that macrostep (its log waits) while the host is suspended.
			labels.Hold(@"busy");
			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: @"busy", count: 1);

			var suspend = host.Suspend().AsTask();

			// The parent suspends in the meantime and disposes its invoke: its result comes after its scope is disposed.
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

			try
			{
				await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => parent.GetResult().AsTask().WaitAsync(timeout.Token));
			}
			finally
			{
				labels.Release();
			}

			await suspend;
		}

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var dispatcher = await secondContainer.GetRequiredService<IStateMachineDispatcher>();
			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"next")) { Type = EventType.External }, CancellationToken.None);

			await labels.WaitFor(label: @"fin", count: 1);

			Assert.AreEqual(expected: 0, labels.Count(@"failed"));

			await host.Stop();
		}
	}

	/// <summary>
	///     The child takes its last step when the parent takes no event any more: the parent learns its end after the
	///     resume, as it would have without the suspend.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow(PersistenceLevel.StableState)]
	[DataRow(PersistenceLevel.Event)]
	[DataRow(PersistenceLevel.Transition)]
	[DataRow(PersistenceLevel.ExecutableAction)]
	public async Task ChildEndsDuringTheSuspend_ParentGetsItsResultAfterTheResume(PersistenceLevel level)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == level);
		var sessionId = SessionId.FromString(@"child-ends-during-the-suspend");
		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var dispatcher = await firstContainer.GetRequiredService<IStateMachineDispatcher>();
			await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

			// The child is on its way to its final state while the host is suspended.
			labels.Hold(@"last");
			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"end")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: @"last", count: 1);

			var suspend = host.Suspend().AsTask();
			labels.Release();
			await suspend;
		}

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			await labels.WaitForAny(@"fin", @"failed");

			Assert.AreEqual(expected: 0, labels.Count(@"failed"), message: "The parent got an error instead of the end of the child.");

			// The child went on from its final state: it did not repeat the step that led there.
			Assert.AreEqual(expected: 1, labels.Count(@"last"));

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
