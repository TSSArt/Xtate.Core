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
using Xtate.Interpreter.Services;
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
///     A machine started by the host and every machine it invokes work on one runtime data object: what the host sets
///     reaches a child that already runs, and what a service of the child sets reaches the services of the root. A
///     persisted
///     tree gets the object back after a resume.
/// </summary>
[TestClass]
public class StateMachineRuntimeDataTest
{
	private const string ProbeType = "urn:test:runtime-data-probe";

	private const string SetType = "urn:test:runtime-data-set";

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="running">
								     <state id="running" initial="idle">
								       <invoke id="child" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="idle">
								             <state id="idle">
								               <onentry><log label="child-idle" /></onentry>
								               <transition event="probe" target="probing" />
								               <transition event="set" target="setting" />
								             </state>
								             <state id="probing">
								               <invoke id="probe" type="urn:test:runtime-data-probe"><content>child</content></invoke>
								               <transition event="done.invoke.probe" target="idle" />
								             </state>
								             <state id="setting">
								               <invoke id="set" type="urn:test:runtime-data-set"><content>child</content></invoke>
								               <transition event="done.invoke.set" target="idle" />
								             </state>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="probeChild"><send target="#_child" event="probe" /></transition>
								       <transition event="setChild"><send target="#_child" event="set" /></transition>
								       <transition event="finish" target="fin" />
								       <transition event="error" target="failed" />
								       <state id="idle">
								         <onentry><log label="root-idle" /></onentry>
								         <transition event="probeRoot" target="probing" />
								       </state>
								       <state id="probing">
								         <invoke id="probe" type="urn:test:runtime-data-probe"><content>root</content></invoke>
								         <transition event="done.invoke.probe" target="idle" />
								       </state>
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	public async Task TheHostAndTheServicesOfEveryMachineInTheTreeWorkOnOneObject()
	{
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("runtime-data-shared");
		await using var container = Container.Create<StateMachineProcessorModule>(services => AddServices(services, labels, probes));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: "child-idle", count: 1);
		await labels.WaitFor(label: "root-idle", count: 1);

		await collection.UpdateRuntimeDataProperty(sessionId, property: "mode", _ => ((DataModelValue)"plan", true));
		await Dispatch(collection, sessionId, name: "probeChild");
		await labels.WaitFor(label: "child-idle", count: 2);
		var childAfterHost = probes.Seen("child");

		await Dispatch(collection, sessionId, name: "setChild");
		await labels.WaitFor(label: "child-idle", count: 3);
		await Dispatch(collection, sessionId, name: "probeRoot");
		await labels.WaitFor(label: "root-idle", count: 2);
		await Dispatch(collection, sessionId, name: "finish");
		await result.GetResult();

		Assert.AreEqual(expected: "plan", childAfterHost, message: "the host write reaches a child started before it");
		Assert.AreEqual(expected: "child", probes.Seen("root"), message: "a service of the child sets the object of the root");
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task AResumedTreeGetsItsRuntimeDataBack()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("runtime-data-resumed");

		await using (var firstContainer = CreateContainer(storageProvider, labels, probes))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var collection = await firstContainer.GetRequiredService<IStateMachineCollection>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
			await labels.WaitFor(label: "child-idle", count: 1);
			await labels.WaitFor(label: "root-idle", count: 1);
			await collection.UpdateRuntimeDataProperty(sessionId, property: "mode", _ => ((DataModelValue)"plan", true));
			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		await using (var secondContainer = CreateContainer(storageProvider, labels, probes))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();
			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			await Dispatch(collection, sessionId, name: "probeChild");
			await labels.WaitFor(label: "child-idle", count: 2);
			await Dispatch(collection, sessionId, name: "probeRoot");
			await labels.WaitFor(label: "root-idle", count: 2);
			await Dispatch(collection, sessionId, name: "finish");
			await labels.WaitFor(label: "fin", count: 1);
			await host.Stop();
		}

		Assert.AreEqual(expected: "plan", probes.Seen("child"));
		Assert.AreEqual(expected: "plan", probes.Seen("root"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	[TestMethod]
	public async Task AWriteForASessionWithoutAMachineFails()
	{
		await using var container = Container.Create<StateMachineProcessorModule>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();

		await Assert.ThrowsExactlyAsync<KeyNotFoundException>(async () => await collection.UpdateRuntimeDataProperty(SessionId.FromString("no-machine"), property: "mode", _ => ((DataModelValue)"plan", true)));
	}

	[TestMethod]
	public async Task ConcurrentUpdatesOfOneProperty_LoseNoChange()
	{
		var runtimeData = new YieldingRuntimeData();

		var results = await Task.WhenAll(Enumerable.Range(start: 0, count: 50).Select(_ => runtimeData.UpdateRuntimeDataProperty(property: "count", Increment).AsTask()));

		Assert.AreEqual(expected: 50, runtimeData.RuntimeData["count"].AsNumber().ToInt32());
		CollectionAssert.AreEquivalent(Enumerable.Range(start: 1, count: 50).ToArray(), results, message: "every update sees the value the one before it wrote");

		static (DataModelValue Value, int Result) Increment(DataModelValue value)
		{
			var count = value.IsUndefined ? 1 : value.AsNumber().ToInt32() + 1;

			return (count, count);
		}
	}

	[TestMethod]
	public async Task AnUpdateThatThrows_ChangesNothing()
	{
		var runtimeData = new StateMachineRuntimeData();
		await runtimeData.UpdateRuntimeDataProperty(property: "mode", _ => ((DataModelValue)"plan", true));

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await runtimeData.UpdateRuntimeDataProperty<bool>(property: "mode", _ => throw new InvalidOperationException()));

		Assert.AreEqual(expected: "plan", runtimeData.RuntimeData["mode"].AsString());
	}

	[TestMethod]
	public async Task AnUpdate_KeepsTheOtherProperties()
	{
		var runtimeData = new StateMachineRuntimeData();
		await runtimeData.UpdateRuntimeDataProperty(property: "mode", _ => ((DataModelValue)"plan", true));

		var previous = await runtimeData.UpdateRuntimeDataProperty(property: "grants", value => ((DataModelValue)"write", value.IsUndefined));

		Assert.IsTrue(previous, "the update saw an unset property");
		Assert.AreEqual(expected: "plan", runtimeData.RuntimeData["mode"].AsString());
		Assert.AreEqual(expected: "write", runtimeData.RuntimeData["grants"].AsString());
	}

	private static ValueTask Dispatch(IStateMachineCollection collection, SessionId sessionId, string name) =>
		collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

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

	/// <summary>The value of <c>mode</c> each probe saw last, by the content of its invoke.</summary>
	private sealed class Probes
	{
		private const string None = "(none)";

		private readonly Dictionary<string, string> _seen = [];

		public string? Seen(string tag)
		{
			lock (_seen)
			{
				return _seen.TryGetValue(tag, out var value) ? value : null;
			}
		}

		public void Add(string tag, DataModelValue runtimeData)
		{
			var mode = runtimeData["mode"];

			lock (_seen)
			{
				_seen[tag] = mode.Type == DataModelValueType.String ? mode.AsString() : None;
			}
		}
	}

	[InstantiatedByIoC]
	private sealed class ProbeService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<ProbeService>(ProbeType);

		public required IStateMachineRuntimeData StateMachineRuntimeData { private get; [SetByIoC] init; }

		public required Probes Probes { private get; [SetByIoC] init; }

		protected override ValueTask<DataModelValue> Execute()
		{
			Probes.Add(RawContent!, StateMachineRuntimeData.RuntimeData);

			return default;
		}
	}

	[InstantiatedByIoC]
	private sealed class SetService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<SetService>(SetType);

		public required IStateMachineRuntimeData StateMachineRuntimeData { private get; [SetByIoC] init; }

		protected override async ValueTask<DataModelValue> Execute()
		{
			await StateMachineRuntimeData.UpdateRuntimeDataProperty(property: "mode", _ => ((DataModelValue)RawContent!, true));

			return default;
		}
	}

	/// <summary>Yields while it stores, so updates that are not applied one after the other would interleave.</summary>
	private sealed class YieldingRuntimeData : StateMachineRuntimeData
	{
		protected override async ValueTask Store(DataModelList properties) => await Task.Yield();
	}
}
