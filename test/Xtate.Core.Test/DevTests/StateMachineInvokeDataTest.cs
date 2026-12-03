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
using Xtate.ExternalServices;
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
///     The invoke data a service sets for its machine reach the machines that machine invokes afterwards and every service
///     those invoke; a change below does not reach the machine above; both survive a suspend and resume of the tree. The
///     first test runs without persistence: every scope of a machine must see one set of invoke data, not a copy each.
/// </summary>
[TestClass]
public class StateMachineInvokeDataTest
{
	private const string ProbeType = "urn:test:invoke-data-probe";

	private const string SetType = "urn:test:invoke-data-set";

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="main">
								     <state id="main" initial="before">
								       <state id="before">
								         <invoke id="probe" type="urn:test:invoke-data-probe"><content>root-before</content></invoke>
								         <transition event="done.invoke.probe" target="setting" />
								       </state>
								       <state id="setting">
								         <invoke id="set" type="urn:test:invoke-data-set"><content>root</content></invoke>
								         <transition event="done.invoke.set" target="running" />
								       </state>
								       <state id="running" initial="probing">
								         <invoke id="child" type="scxml">
								           <content>
								             <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="before">
								               <state id="before">
								                 <invoke id="probe" type="urn:test:invoke-data-probe"><content>child-before</content></invoke>
								                 <transition event="done.invoke.probe" target="setting" />
								               </state>
								               <state id="setting">
								                 <invoke id="set" type="urn:test:invoke-data-set"><content>child</content></invoke>
								                 <transition event="done.invoke.set" target="after" />
								               </state>
								               <state id="after">
								                 <invoke id="probe" type="urn:test:invoke-data-probe"><content>child-after</content></invoke>
								                 <transition event="done.invoke.probe" target="idle" />
								               </state>
								               <state id="idle">
								                 <onentry><log label="child-idle" /></onentry>
								                 <transition event="again" target="after" />
								               </state>
								             </scxml>
								           </content>
								         </invoke>
								         <transition event="againChild"><send target="#_child" event="again" /></transition>
								         <transition event="finish" target="fin" />
								         <state id="probing">
								           <invoke id="probe" type="urn:test:invoke-data-probe"><content>root-after</content></invoke>
								           <transition event="done.invoke.probe" target="idle" />
								         </state>
								         <state id="idle">
								           <onentry><log label="root-idle" /></onentry>
								           <transition event="againRoot" target="probing" />
								         </state>
								       </state>
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	public async Task AnInvokedMachineStartsWithTheInvokeDataOfItsParent_AndItsOwnChangeStaysBelow()
	{
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("invoke-data-inherited");

		await using var container = Container.Create<StateMachineProcessorModule>(services => AddServices(services, labels, probes));

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		await labels.WaitFor(label: "child-idle", count: 1);
		await labels.WaitFor(label: "root-idle", count: 1);

		// The child has set its own value by now: the root must still see its own.
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("againRoot")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: "root-idle", count: 2);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
		await result.GetResult();

		Assert.AreEqual(Probes.None, probes.Seen("root-before"), message: "a machine started by the host has no invoke data");
		Assert.AreEqual(expected: "root", probes.Seen("root-after"), message: "a service sees what a service of its machine set, and not what the child set");
		Assert.AreEqual(expected: "root", probes.Seen("child-before"), message: "an invoked machine starts with the invoke data of its parent");
		Assert.AreEqual(expected: "child", probes.Seen("child-after"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task TheInvokeDataSurviveASuspendAndResume()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("invoke-data-resumed");

		await using (var firstContainer = CreateContainer(storageProvider, labels, probes))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

			await labels.WaitFor(label: "child-idle", count: 1);
			await labels.WaitFor(label: "root-idle", count: 1);

			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		probes.Clear();

		await using (var secondContainer = CreateContainer(storageProvider, labels, probes))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			// Each resumed machine runs a probe again: the probe reads the invoke data restored for that machine.
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("againChild")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "child-idle", count: 2);
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("againRoot")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "root-idle", count: 2);

			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "fin", count: 1);

			await host.Stop();
		}

		Assert.AreEqual(expected: "child", probes.Seen("child-after"));
		Assert.AreEqual(expected: "root", probes.Seen("root-after"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	/// <summary>
	///     What a machine inherited is stored with its definition, not with its own changes: a resume without the changes
	///     (as after a crash before they were written) still gives the machine what it inherited.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	public async Task AResumedMachineKeepsWhatItInherited_WithoutItsOwnChanges()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("invoke-data-inherited-resumed");

		await using (var firstContainer = CreateContainer(storageProvider, labels, probes))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

			await labels.WaitFor(label: "child-idle", count: 1);
			await labels.WaitFor(label: "root-idle", count: 1);

			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		foreach (var partition in storageProvider.Partitions.ToList())
		{
			if (partition != "sm-" + sessionId)
			{
				await storageProvider.RemoveTransactionalStorage(partition, key: "ivd");
			}
		}

		probes.Clear();

		await using (var secondContainer = CreateContainer(storageProvider, labels, probes))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("againChild")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "child-idle", count: 2);

			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "fin", count: 1);

			await host.Stop();
		}

		Assert.AreEqual(expected: "root", probes.Seen("child-after"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels, Probes probes) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 AddServices(services, labels, probes);
																		 });

	private static void AddServices(IServiceCollection services, Labels labels, Probes probes)
	{
		services.AddConstant<ILogController>(labels);
		services.AddConstant(probes);
		services.AddType<ProbeService>();
		services.AddImplementation<ProbeService.Provider>().For<IExternalServiceProvider>();
		services.AddType<SetService>();
		services.AddImplementation<SetService.Provider>().For<IExternalServiceProvider>();
	}

	private sealed class Probes
	{
		public const string None = "(none)";

		private readonly Dictionary<string, string> _seen = [];

		/// <summary>The value of the property <c>value</c> the probe with this tag saw last.</summary>
		public string? Seen(string tag)
		{
			lock (_seen)
			{
				return _seen.TryGetValue(tag, out var value) ? value : null;
			}
		}

		public void Add(string tag, DataModelValue invokeData)
		{
			var value = invokeData["value"];

			lock (_seen)
			{
				_seen[tag] = value.Type == DataModelValueType.String ? value.AsString() : None;
			}
		}

		public void Clear()
		{
			lock (_seen)
			{
				_seen.Clear();
			}
		}
	}

	[InstantiatedByIoC]
	private sealed class ProbeService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<ProbeService>(ProbeType);

		public required IStateMachineInvokeData StateMachineInvokeData { private get; [SetByIoC] init; }

		public required Probes Probes { private get; [SetByIoC] init; }

		protected override ValueTask<DataModelValue> Execute()
		{
			Probes.Add(RawContent!, StateMachineInvokeData.InvokeData);

			return default;
		}
	}

	[InstantiatedByIoC]
	private sealed class SetService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<SetService>(SetType);

		public required IStateMachineInvokeData StateMachineInvokeData { private get; [SetByIoC] init; }

		protected override async ValueTask<DataModelValue> Execute()
		{
			await StateMachineInvokeData.SetInvokeDataProperty(property: "value", RawContent!);

			return default;
		}
	}
}
