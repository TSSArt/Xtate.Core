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
///     The host data a host gives a state machine reaches every machine it invokes and every service those invoke (read
///     from
///     the scope of the machine), and survives a suspend and resume of the whole tree.
/// </summary>
[TestClass]
public class StateMachineHostDataTest
{
	private const string ProbeType = "urn:test:host-data-probe";

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
								     <state id="a">
								       <invoke id="probe" type="urn:test:host-data-probe" />
								       <invoke id="child" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
								             <state id="w">
								               <invoke id="probe" type="urn:test:host-data-probe" />
								               <transition event="done.invoke.probe" target="idle" />
								             </state>
								             <state id="idle">
								               <onentry><log label="probed" /></onentry>
								               <transition event="again" target="w" />
								             </state>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="again"><send target="#_child" event="again" /></transition>
								       <transition event="finish" target="fin" />
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	public async Task InvokedMachinesAndServicesGetTheHostDataOfTheRoot()
	{
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("host-data-inherited");

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, probes);

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId, HostData = HostData("instance-1") }, SecurityContext.Standard);

		await labels.WaitFor(label: "probed", count: 1);
		await probes.WaitFor(count: 2);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
		await result.GetResult();

		CollectionAssert.AreEqual(new[] { "instance-1", "instance-1" }, probes.InstanceIds);
		Assert.AreEqual(expected: 0, labels.Count("failed"));

		// The probe of the root sees the root; the probe of the child sees the child, then the root.
		var lineages = probes.Lineages;
		CollectionAssert.Contains(lineages, element: "host-data-inherited");
		Assert.IsTrue(lineages.Exists(static lineage => lineage.Split('/') is [_, "host-data-inherited"]), string.Join(separator: ", ", lineages));
	}

	[TestMethod]
	public async Task AMachineWithoutHostDataGivesNone()
	{
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("host-data-none");

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels, probes);

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		await labels.WaitFor(label: "probed", count: 1);
		await probes.WaitFor(count: 2);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
		await result.GetResult();

		CollectionAssert.AreEqual(new[] { Probes.None, Probes.None }, probes.InstanceIds);
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task TheHostDataSurvivesASuspendAndResume()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var probes = new Probes();
		var sessionId = SessionId.FromString("host-data-resumed");

		await using (var firstContainer = CreateContainer(storageProvider, labels, probes))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId, HostData = HostData("instance-1") }, SecurityContext.Standard);

			await labels.WaitFor(label: "probed", count: 1);
			await probes.WaitFor(count: 2);

			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		await using (var secondContainer = CreateContainer(storageProvider, labels, probes))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			// The resumed child runs its probe again: the probe reads the host data restored for the child.
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("again")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "probed", count: 2);

			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "fin", count: 1);

			await host.Stop();
		}

		var instanceIds = probes.InstanceIds;
		Assert.IsGreaterThanOrEqualTo(lowerBound: 3, instanceIds.Count);
		Assert.IsTrue(instanceIds.TrueForAll(static key => key == "instance-1"), string.Join(separator: ", ", instanceIds));

		// The resumed child is below the root again: the lineage is built again from its parent.
		var lineages = probes.Lineages;
		Assert.IsTrue(lineages.FindAll(static lineage => lineage.Split('/') is [_, "host-data-resumed"]).Count >= 2, string.Join(separator: ", ", lineages));
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	private static DataModelValue HostData(string instanceId) => new DataModelList { { "instanceId", instanceId } };

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels, Probes probes) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogController>(labels);
																			 services.AddConstant(probes);
																			 services.AddType<ProbeService>();
																			 services.AddImplementation<ProbeService.Provider>().For<IExternalServiceProvider>();
																		 });

	private sealed class Probes
	{
		public const string None = "(none)";

		private readonly List<string> _instanceIds = [];

		private readonly List<string> _lineages = [];

		public List<string> InstanceIds
		{
			get
			{
				lock (_instanceIds)
				{
					return [.. _instanceIds];
				}
			}
		}

		/// <summary>The lineage each probe saw, the session ids joined with <c>/</c>.</summary>
		public List<string> Lineages
		{
			get
			{
				lock (_lineages)
				{
					return [.. _lineages];
				}
			}
		}

		public void AddLineage(IReadOnlyList<SessionId> lineage)
		{
			lock (_lineages)
			{
				_lineages.Add(string.Join(separator: "/", lineage.Select(static id => id.Value)));
			}
		}

		public void Add(DataModelValue hostData)
		{
			var instanceId = hostData["instanceId"];

			lock (_instanceIds)
			{
				_instanceIds.Add(instanceId.Type == DataModelValueType.String ? instanceId.AsString() : None);
			}
		}

		public async Task WaitFor(int count)
		{
			var deadline = DateTime.UtcNow.AddSeconds(10);

			while (InstanceIds.Count < count)
			{
				if (DateTime.UtcNow > deadline)
				{
					throw new AssertFailedException($"No probe #{count}. Probes: {string.Join(separator: ", ", InstanceIds)}");
				}

				await Task.Delay(millisecondsDelay: 10);
			}
		}
	}

	[InstantiatedByIoC]
	private sealed class ProbeService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<ProbeService>(ProbeType);

		public required IStateMachineHostData StateMachineHostData { private get; [SetByIoC] init; }

		public required IStateMachineLineage StateMachineLineage { private get; [SetByIoC] init; }

		public required Probes Probes { private get; [SetByIoC] init; }

		protected override ValueTask<DataModelValue> Execute()
		{
			Probes.AddLineage(StateMachineLineage.Lineage);
			Probes.Add(StateMachineHostData.HostData);

			return default;
		}
	}

	private sealed class Labels : ILogController
	{
		private readonly List<string> _labels = [];

	#region Interface ILogController

		public ValueTask Log(string? message, DataModelValue arguments)
		{
			lock (_labels)
			{
				_labels.Add(message ?? "");
			}

			return default;
		}

		public bool IsEnabled => true;

	#endregion

		public int Count(string label)
		{
			lock (_labels)
			{
				return _labels.Count(item => item == label);
			}
		}

		public async Task WaitFor(string label, int count)
		{
			var deadline = DateTime.UtcNow.AddSeconds(10);

			while (Count(label) < count)
			{
				if (DateTime.UtcNow > deadline)
				{
					lock (_labels)
					{
						throw new AssertFailedException($"No '{label}' #{count}. Labels: {string.Join(separator: ", ", _labels)}");
					}
				}

				await Task.Delay(millisecondsDelay: 10);
			}
		}
	}
}
