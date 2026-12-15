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
///     Two root machines, each with an invoked child, run in one host. The tree of the first is suspended alone: the
///     second goes on, and the first is resumed in the same host and goes on from where it stopped.
/// </summary>
[TestClass]
public class SuspendOneTreeTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
								     <state id="p">
								       <invoke id="c" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
								             <state id="s1">
								               <transition event="work" target="s2"><log label="busy" /></transition>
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

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task OneTreeSuspended_OtherGoesOnAndTheFirstIsResumedInTheSameHost()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionA = SessionId.FromString(@"suspend-one-tree-a");
		var sessionB = SessionId.FromString(@"suspend-one-tree-b");
		var labels = new Labels();

		await using var container = CreateContainer(storageProvider, persistenceOptions, labels);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var resultA = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionA }, SecurityContext.Standard);
		var resultB = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionB }, SecurityContext.Standard);

		// The child of A is in s2 when its tree is suspended.
		await Send(dispatcher, sessionA, name: @"go");
		await labels.WaitFor(label: @"s2", count: 1);

		await trees.SuspendTree(sessionA);

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => resultA.GetResult().AsTask());
		Assert.IsTrue(storageProvider.ContainsPartition("sm-" + sessionA), message: "The storage of A was removed.");

		// B was not suspended with A.
		await Send(dispatcher, sessionB, name: @"go");
		await labels.WaitFor(label: @"s2", count: 2);
		await Send(dispatcher, sessionB, name: @"next");
		await resultB.GetResult();
		Assert.AreEqual(expected: 1, labels.Count(@"fin"));

		// A is resumed in the same host: its child is still in s2.
		var resumedA = await scopeManager.Start(new ResumedStateMachine(sessionA), SecurityContext.Standard);
		await Send(dispatcher, sessionA, name: @"next");
		await resumedA.GetResult();

		Assert.AreEqual(expected: 2, labels.Count(@"fin"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task TreeSuspendedWhileChildIsBusy_EndsWithTheChildAndIsResumedOnlyThen()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"suspend-tree-child-busy");
		var labels = new Labels();

		await using var container = CreateContainer(storageProvider, persistenceOptions, labels);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		// The child takes "work" and stays in the middle of that macrostep (its log waits) while its tree is suspended.
		labels.Hold(@"busy");
		await Send(dispatcher, sessionId, name: @"go");
		await labels.WaitFor(label: @"busy", count: 1);

		var suspend = trees.SuspendTree(sessionId).AsTask();
		Task<StateMachineResult> resume;

		try
		{
			// The root suspends and leaves the memory first; the tree has not ended.
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());

			Assert.IsFalse(suspend.IsCompleted);
			Assert.IsFalse(trees.SuspendTree(sessionId).IsCompleted);

			// A resume asked for now waits for the end of the tree: the child of the previous stay is still in memory.
			resume = scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask();
		}
		finally
		{
			labels.Release();
		}

		await suspend;

		var resumed = await resume;
		await Send(dispatcher, sessionId, name: @"next");
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspended_TreesAreSuspendedWithItAndResumedInTheNextHostWhenAsked()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"suspend-trees-with-host");
		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var dispatcher = await firstContainer.GetRequiredService<IStateMachineDispatcher>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

			await Send(dispatcher, sessionId, name: @"go");
			await labels.WaitFor(label: @"s2", count: 1);

			await host.Suspend();

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			// Nothing is resumed when the host starts: the machine is resumed when the host is asked to.
			var scopeManager = await secondContainer.GetRequiredService<IStateMachineScopeManager>();
			var dispatcher = await secondContainer.GetRequiredService<IStateMachineDispatcher>();

			Assert.IsNull((await secondContainer.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId));

			await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
			await Send(dispatcher, sessionId, name: @"next");

			await labels.WaitFor(label: @"fin", count: 1);

			Assert.AreEqual(expected: 0, labels.Count(@"failed"));

			await host.Stop();
		}
	}

	private static Container CreateContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																				 {
																					 services.AddConstant(storageProvider);
																					 services.AddConstant(persistenceOptions);
																					 services.AddConstant<ILogController>(labels);
																					 new SharedServicesRecorder().AddTo(services);
																				 });

	private static ValueTask Send(IStateMachineDispatcher dispatcher, SessionId sessionId, string name) =>
		dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
}
