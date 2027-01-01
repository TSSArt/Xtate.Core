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
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     Both hosts of persisted state machines, the one that keeps all its state machines and the one that resumes them on
///     demand, restore the permissions of a root alike: a new root keeps what it starts with, a resumed root runs with
///     what it keeps whatever the one who resumes it passes, the machines it invokes get the same, and a root that keeps
///     nothing is not resumed and is forgotten.
/// </summary>
[TestClass]
public class ResumeRestoresKeptPermissionsTest
{
	private const string KeepsAll = "keeps all";

	private const string OnDemand = "on demand";

	private const int NotKeptEventId = 15401;

	private const int ResumedAllEventId = 15403;

	private const string ProbeType = "urn:test:kept-permissions-probe";

	/// <summary>The permissions the root is started with: no named context has exactly these.</summary>
	private const SecurityPermissions Started = SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="running">
								     <state id="running" initial="idle">
								       <invoke id="child" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="idle">
								             <state id="idle">
								               <onentry><log label="child-idle" /></onentry>
								               <transition event="probe" target="probing" />
								             </state>
								             <state id="probing">
								               <invoke id="probe" type="urn:test:kept-permissions-probe"><content>child</content></invoke>
								               <transition event="done.invoke.probe" target="idle" />
								             </state>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="probeChild"><send target="#_child" event="probe" /></transition>
								       <transition event="error" target="failed" />
								       <state id="idle">
								         <onentry><log label="root-idle" /></onentry>
								         <transition event="probeRoot" target="probing" />
								       </state>
								       <state id="probing">
								         <invoke id="probe" type="urn:test:kept-permissions-probe"><content>root</content></invoke>
								         <transition event="done.invoke.probe" target="idle" />
								       </state>
								     </state>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[DataRow(KeepsAll)]
	[DataRow(OnDemand)]
	[Timeout(30000)]
	public async Task NewRoot_RunsWithThePermissionsItIsStartedWith_AndSoDoesTheMachineItInvokes_AndTheyAreKept(string hostKind)
	{
		var sessionId = SessionId.FromString("kept-permissions-new-" + hostKind.Replace(oldChar: ' ', newChar: '-'));
		var labels = new Labels();
		var probes = new Probes();

		await using var container = CreateContainer(hostKind, new StateMachinePersistenceTest.TestStorage(), labels, probes, new SharedServicesRecorder());
		var scopeManager = await StartHost(container);
		await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Create(Started));
		await labels.WaitFor(label: "root-idle", count: 1);
		await labels.WaitFor(label: "child-idle", count: 1);

		await Probe(container, labels, sessionId, rootIdle: 2, childIdle: 2);

		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, probes.Seen("root"));
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, probes.Seen("child"));

		var keptRoot = await container.GetRequiredService<KeptRoot>();

		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, (await keptRoot.Restore(new ResumedStateMachine(sessionId)))?.Permissions);
		Assert.AreEqual(expected: 0, labels.Count("failed"));

		await Suspend(container);
	}

	[TestMethod]
	[DataRow(KeepsAll, nameof(SecurityContext.NoAccess))]
	[DataRow(KeepsAll, nameof(SecurityContext.Standard))]
	[DataRow(KeepsAll, nameof(SecurityContext.FullAccess))]
	[Timeout(30000)]
	public async Task RootResumedByTheHostThatKeepsAll_RunsWithThePermissionsItKeeps_WhateverTheCallerPasses(string hostKind, string caller)
	{
		var sessionId = SessionId.FromString("kept-permissions-keeps-all-" + caller);
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var probes = new Probes();

		await using (var first = CreateContainer(hostKind, storageProvider, labels, probes, new SharedServicesRecorder()))
		{
			var scopeManager = await first.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Create(Started));
			await labels.WaitFor(label: "root-idle", count: 1);
			await labels.WaitFor(label: "child-idle", count: 1);
			await Suspend(first);
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}

		await using var second = CreateContainer(hostKind, storageProvider, labels, probes, new SharedServicesRecorder());
		var resumingScopeManager = await second.GetRequiredService<IStateMachineScopeManager>();
		await resumingScopeManager.Start(new ResumedStateMachine(sessionId), Context(caller));

		await Probe(second, labels, sessionId, rootIdle: 2, childIdle: 2);

		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, probes.Seen("root"));
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, probes.Seen("child"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));

		await Suspend(second);
	}

	[TestMethod]
	[DataRow(OnDemand, nameof(SecurityContext.NoAccess))]
	[DataRow(OnDemand, nameof(SecurityContext.Standard))]
	[DataRow(OnDemand, nameof(SecurityContext.FullAccess))]
	[Timeout(30000)]
	public async Task RootResumedOnDemand_RunsWithThePermissionsItKeeps_WhateverTheCallerPasses(string hostKind, string caller)
	{
		var sessionId = SessionId.FromString("kept-permissions-on-demand-" + caller);
		var labels = new Labels();
		var probes = new Probes();

		await using var container = CreateContainer(hostKind, new StateMachinePersistenceTest.TestStorage(), labels, probes, new SharedServicesRecorder());
		var scopeManager = await StartHost(container);
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Create(Started));
		await labels.WaitFor(label: "root-idle", count: 1);
		await labels.WaitFor(label: "child-idle", count: 1);
		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());

		await scopeManager.Start(new ResumedStateMachine(sessionId), Context(caller));

		await Probe(container, labels, sessionId, rootIdle: 2, childIdle: 2);

		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, probes.Seen("root"));
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, probes.Seen("child"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));

		await Suspend(container);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task RegisteredRootThatKeepsNothing_IsNotResumedByTheHostThatKeepsAll_AndIsUnregistered()
	{
		var sessionId = SessionId.FromString("kept-permissions-nothing-keeps-all");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var probes = new Probes();

		await using (var first = CreateContainer(KeepsAll, storageProvider, labels, probes, new SharedServicesRecorder()))
		{
			var scopeManager = await first.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Create(Started));
			await labels.WaitFor(label: "root-idle", count: 1);
			await labels.WaitFor(label: "child-idle", count: 1);
			await Suspend(first);
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}

		// The root stays registered, and what it kept is gone.
		await storageProvider.RemoveAllTransactionalStorage(partition: "sm-kept-permissions-nothing-keeps-all", section: null);

		var refused = new LogRecorder<PersistedStateMachineScopeManager>();

		await using (var second = CreateContainer(KeepsAll, storageProvider, labels, probes, new SharedServicesRecorder(), refused))
		{
			var scopeManager = await second.GetRequiredService<IStateMachineScopeManager>();

			await Assert.ThrowsExactlyAsync<PersistenceException>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.FullAccess).AsTask());
		}

		Assert.AreEqual(Level.Warning, refused.Records.Single(static record => record.EventId == NotKeptEventId).Level);

		// The host started next finds no registered root: neither one to resume nor one that keeps nothing.
		var recorder = new LogRecorder<PersistedStateMachineScopeManager>();

		await using var third = CreateContainer(KeepsAll, storageProvider, labels, probes, new SharedServicesRecorder(), recorder);
		var host = await third.GetRequiredService<IStateMachineHost>();
		await host.Start();

		Assert.IsFalse(recorder.Records.Any(record => record.EventId == NotKeptEventId), message: "The root is still registered.");
		Assert.Contains(substring: "Registered: [0]", recorder.Records.Single(record => record.EventId == ResumedAllEventId).Message!);
		Assert.AreEqual(expected: 1, labels.Count("root-idle"));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task SuspendedRootThatKeepsNothing_IsNotResumedOnDemand_AndTheDirectoryIsToldSo()
	{
		var sessionId = SessionId.FromString("kept-permissions-nothing-on-demand");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var shared = new SharedServicesRecorder();

		await using var container = CreateContainer(OnDemand, storageProvider, labels, new Probes(), shared);
		var scopeManager = await StartHost(container);
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Create(Started));
		await labels.WaitFor(label: "root-idle", count: 1);
		await labels.WaitFor(label: "child-idle", count: 1);
		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());

		Assert.AreEqual(expected: 0, shared.MachineEndedCount(sessionId));

		await storageProvider.RemoveAllTransactionalStorage(partition: "sm-kept-permissions-nothing-on-demand", section: null);

		await Assert.ThrowsExactlyAsync<PersistenceException>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.FullAccess).AsTask());

		Assert.AreEqual(expected: 0, shared.MachineEndedCount(sessionId));
		Assert.Contains(expected: "nothing-kept:kept-permissions-nothing-on-demand", shared.Log);
		Assert.AreEqual(expected: 1, labels.Count("root-idle"));
	}

	private static SecurityContext Context(string name) =>
		name switch
		{
			nameof(SecurityContext.NoAccess)   => SecurityContext.NoAccess,
			nameof(SecurityContext.Standard)   => SecurityContext.Standard,
			nameof(SecurityContext.FullAccess) => SecurityContext.FullAccess,
			_                                  => throw new ArgumentOutOfRangeException(nameof(name), name, message: null)
		};

	/// <summary>Lets the root and the machine it invokes each run the probe once more, and waits until both did.</summary>
	private static async Task Probe(Container container,
									Labels labels,
									SessionId sessionId,
									int rootIdle,
									int childIdle)
	{
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("probeRoot")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: "root-idle", rootIdle);
		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("probeChild")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: "child-idle", childIdle);
	}

	private static async Task<IStateMachineScopeManager> StartHost(Container container)
	{
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		return await container.GetRequiredService<IStateMachineScopeManager>();
	}

	private static async Task Suspend(Container container) => await (await container.GetRequiredService<IPersistedStateMachineScopeManager>()).SuspendAll();

	private static Container CreateContainer(string hostKind,
											 IStorageProvider storageProvider,
											 Labels labels,
											 Probes probes,
											 SharedServicesRecorder shared,
											 LogRecorder<PersistedStateMachineScopeManager>? recorder = null)
	{
		return hostKind == OnDemand
			? Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(AddServices)
			: Container.Create<StateMachineProcessorModule, PersistenceModule>(AddServices);

		void AddServices(IServiceCollection services)
		{
			services.AddConstant(storageProvider);
			services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
			services.AddConstant<ILogController>(labels);
			services.AddConstant(probes);
			services.AddType<ProbeService>();
			services.AddImplementation<ProbeService.Provider>().For<IExternalServiceProvider>();

			if (hostKind == OnDemand)
			{
				shared.AddTo(services);
			}

			if (recorder is not null)
			{
				services.AddConstant<ILogger<PersistedStateMachineScopeManager>>(recorder);
			}
		}
	}

	/// <summary>The permissions each probe ran with last, by its tag.</summary>
	private sealed class Probes
	{
		private readonly Dictionary<string, SecurityPermissions> _seen = [];

		public SecurityPermissions? Seen(string tag)
		{
			lock (_seen)
			{
				return _seen.TryGetValue(tag, out var permissions) ? permissions : null;
			}
		}

		public void Add(string tag, SecurityPermissions permissions)
		{
			lock (_seen)
			{
				_seen[tag] = permissions;
			}
		}
	}

	/// <summary>Records the permissions of the scope it is invoked in: those of its state machine.</summary>
	[InstantiatedByIoC]
	private sealed class ProbeService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<ProbeService>(ProbeType);

		public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

		public required Probes Probes { private get; [SetByIoC] init; }

		protected override ValueTask<DataModelValue> Execute()
		{
			Probes.Add(RawContent!, SecurityContext.Permissions);

			return default;
		}
	}
}
