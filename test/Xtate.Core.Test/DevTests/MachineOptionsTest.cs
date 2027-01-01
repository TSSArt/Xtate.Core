// Copyright © 2019-2027 Sergii Artemenko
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
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options.DependencyInjection;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;
using Xtate.StateMachineOptions.DependencyInjection;
using Options = Xtate.StateMachineOptions.StateMachineOptions;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A state machine has options of its own on top of those of the host (
///     <see cref="StateMachineClass.Configure{TOptions}" />):
///     how it is persisted, with the machines it invokes, and how long its tree may be idle.
/// </summary>
[TestClass]
public class MachineOptionsTest
{
	private const string KeepsAll = "keeps all";

	private const string OnDemand = "on demand";

	private const string ParentWithChild = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
										     <state id="p">
										       <onentry><log label="parent-entered" /></onentry>
										       <onexit><log label="parent-exit" /></onexit>
										       <invoke id="c" type="scxml">
										         <content>
										           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										             <state id="s">
										               <onentry><log label="child-entered" /></onentry>
										               <onexit><log label="child-exit" /></onexit>
										             </state>
										           </scxml>
										         </content>
										       </invoke>
										       <transition event="fail"><send event="lost" target="#_scxml_nobody" /></transition>
										       <transition event="ping"><log label="ping" /></transition>
										     </state>
										   </scxml>
										   """;

	private static readonly TimeSpan HostIdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DataRow(KeepsAll)]
	[DataRow(OnDemand)]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task MachineWithoutPersistence_LeavesNothingInTheStorage_IsDestroyedByASuspendOfTheHost_AndIsNotResumed(string hostKind)
	{
		var sessionId = SessionId.FromString("machine-options-none-" + hostKind.Replace(oldChar: ' ', newChar: '-'));
		var storage = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var invokes = new LogRecorder<PersistedExternalServiceController>();

		await using (var container = CreateContainer(
						 hostKind, storage, labels, new Witness(), new SchedulerClock(), services => services.AddConstant<ILogger<PersistedExternalServiceController>>(invokes)))
		{
			var host = await StartHost(container);
			var result = await Start(container, NewMachine(sessionId, static options => options.PersistenceLevel = PersistenceLevel.None));
			await labels.WaitFor(label: "child-entered", count: 1);

			// Neither the machine nor the one it invoked has a storage.
			Assert.AreEqual(expected: 0, storage.Partitions.Count(static partition => partition.StartsWith("sm-")));

			await host.Suspend();

			await Assert.ThrowsAsync<StateMachineDestroyedException>(() => result.GetResult().AsTask());
		}

		Assert.AreEqual(expected: 1, labels.Count("parent-exit"));
		Assert.AreEqual(expected: 1, labels.Count("child-exit"));

		// The end of the invoked machine was asked for: it is no failure.
		Assert.AreEqual(expected: 0, invokes.Records.Count(static record => record.Level is Level.Warning or Level.Error));

		await using var next = CreateContainer(hostKind, storage, labels, new Witness(), new SchedulerClock());
		await StartHost(next);

		// The session is free: nothing of the machine is kept.
		await Start(next, NewMachine(sessionId, static options => options.PersistenceLevel = PersistenceLevel.None));
		await labels.WaitFor(label: "parent-entered", count: 2);

		Assert.AreEqual(expected: 2, labels.Count("parent-entered"));
	}

	[TestMethod]
	[DataRow(KeepsAll)]
	[DataRow(OnDemand)]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task LevelOfAMachine_IsThatOfTheMachinesItInvokes_AndIsRestoredWithItsOtherOptions(string hostKind)
	{
		var sessionId = SessionId.FromString("machine-options-level-" + hostKind.Replace(oldChar: ' ', newChar: '-'));
		var storage = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var started = new Witness();

		await using (var container = CreateContainer(hostKind, storage, labels, started, new SchedulerClock()))
		{
			var host = await StartHost(container);
			var result = await Start(
				container, NewMachine(
					sessionId, static options =>
							   {
								   options.PersistenceLevel = PersistenceLevel.Event;
								   options.UnhandledErrorBehaviour = UnhandledErrorBehaviour.IgnoreError;
								   options.XIncludeAllowed = true;
								   options.XIncludeMaxNestingLevel = 3;
								   options.DestroyOnIdleTimeout = TimeSpan.FromDays(2);
							   }));
			await labels.WaitFor(label: "child-entered", count: 1);
			await host.Suspend();
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}

		started.AssertSeen(isRoot: true, options: "Event IgnoreError XInclude=True/3 DestroyOnIdle=2.00:00:00");
		started.AssertSeen(isRoot: false, options: "Event DestroyStateMachine XInclude=False/16 DestroyOnIdle=-00:00:00.0010000");

		var resumed = new Witness();

		await using var next = CreateContainer(hostKind, storage, labels, resumed, new SchedulerClock());
		await StartHost(next);

		if (hostKind == OnDemand)
		{
			await (await next.GetRequiredService<IOnDemandStateMachineScopeManager>()).ResumeTree(sessionId);
		}

		// The error of the send is ignored by the resumed machine too: it goes on.
		await Send(next, sessionId, name: "fail");
		await Send(next, sessionId, name: "ping");
		await labels.WaitFor(label: "ping", count: 1);
		await resumed.WaitForBoth();

		resumed.AssertSeen(isRoot: true, options: "Event IgnoreError XInclude=True/3 DestroyOnIdle=2.00:00:00");
		resumed.AssertSeen(isRoot: false, options: "Event DestroyStateMachine XInclude=False/16 DestroyOnIdle=-00:00:00.0010000");
		Assert.AreEqual(expected: 1, labels.Count("parent-entered"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task IdleTimeoutOfAMachine_IsThatOfItsTree_AlsoAfterAResume()
	{
		var sessionId = SessionId.FromString("machine-options-idle");
		var ofHost = SessionId.FromString("machine-options-idle-of-host");
		var notKept = SessionId.FromString("machine-options-idle-not-kept");
		var labels = new Labels();

		await using var container = CreateContainer(OnDemand, new StateMachinePersistenceTest.TestStorage(), labels, new Witness(), new SchedulerClock());
		await StartHost(container);
		var scopeManager = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		var result = await Start(container, NewMachine(sessionId, static options => options.SuspendOnIdleTimeout = TimeSpan.FromHours(3)));
		await Start(container, NewMachine(ofHost, static _ => { }));
		await Start(container, NewMachine(notKept, static options => options.PersistenceLevel = PersistenceLevel.None));

		Assert.AreEqual(TimeSpan.FromHours(3), trees.Find(sessionId)!.IdleTimeout);
		Assert.AreEqual(TimeSpan.FromMinutes(1), trees.Find(ofHost)!.IdleTimeout);
		Assert.AreEqual(Timeout.InfiniteTimeSpan, trees.Find(notKept)!.IdleTimeout);

		await scopeManager.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		await scopeManager.ResumeTree(sessionId);

		Assert.AreEqual(TimeSpan.FromHours(3), trees.Find(sessionId)!.IdleTimeout);
	}

	/// <summary>
	///     The process ended with the machine in memory: the next host finds out that nothing is kept of it, while the program
	///     starts its session again. The directory must not forget the new machine.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task NewMachineOfASessionTheHostIsJustGivingUp_StaysKnownToTheDirectory()
	{
		var sessionId = SessionId.FromString("machine-options-crash");
		var storage = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		// Not disposed before the next host starts, as a process that crashed.
		await using var crashed = CreateContainer(OnDemand, storage, labels, new Witness(), new SchedulerClock());
		await StartHost(crashed);
		await Start(crashed, NewMachine(sessionId, static options => options.PersistenceLevel = PersistenceLevel.None));
		await labels.WaitFor(label: "child-entered", count: 1);

		var held = new HeldRootStorage(storage);
		await using var next = CreateContainer(OnDemand, held, labels, new Witness(), new SchedulerClock());
		await StartHost(next);
		await held.FirstRead;

		var start = Start(next, NewMachine(sessionId, static _ => { }));

		Assert.AreEqual(expected: 1, held.Reads);

		held.Release();
		await start;

		Assert.AreEqual(sessionId, await (await next.GetRequiredService<IStateMachineDirectory>()).FindRoot(sessionId));
	}

	/// <summary>A machine that is not kept locks no storage: only the directory knows that another host has it.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ResumeOfAMachineThatIsInMemoryOfAnotherHost_DoesNotTellTheDirectoryThatItEnded()
	{
		var sessionId = SessionId.FromString("machine-options-another-host");
		var shared = new SharedServicesRecorder();
		shared.InAnotherHost.Add(sessionId);

		await using var container = CreateContainer(OnDemand, new StateMachinePersistenceTest.TestStorage(), new Labels(), new Witness(), new SchedulerClock(), shared.AddTo);
		await StartHost(container);

		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => Start(container, new ResumedStateMachine(sessionId)));

		Assert.AreEqual(expected: 0, shared.MachineEndedCount(sessionId));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task LevelOfAMachine_InAHostWithoutPersistence_IsToldInTheLogAndHasNoEffect()
	{
		var labels = new Labels();
		var recorder = new LogRecorder<StateMachineScopeManager>();

		await using var container = Container.Create<StateMachineProcessorModule, StateMachineOptionsModule>(services =>
																											 {
																												 services.AddConstant<ILogController>(labels);
																												 services.AddConstant<ILogger<StateMachineScopeManager>>(recorder);
																											 });
		await Start(container, NewMachine(SessionId.FromString("machine-options-off"), static options => options.PersistenceLevel = PersistenceLevel.StableState));
		await labels.WaitFor(label: "parent-entered", count: 1);

		var record = recorder.Records.Single(static record => record.Level == Level.Warning);

		Assert.AreEqual(expected: 14908, record.EventId);
	}

	/// <summary>
	///     What a machine allows itself is told once for it, not for the machine it invokes; what the host allows to all
	///     is not.
	/// </summary>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task XIncludeAndIgnoredErrorsOfAMachine_AreToldInTheLogUnlessTheHostAllowsThem(bool allowedByHost)
	{
		var labels = new Labels();
		var recorder = new LogRecorder<StateMachineScopeManager>();
		Action<Options> relax = static options =>
								{
									options.XIncludeAllowed = true;
									options.UnhandledErrorBehaviour = UnhandledErrorBehaviour.IgnoreError;
								};

		await using var container = Container.Create<StateMachineProcessorModule, StateMachineOptionsModule>(services =>
																											 {
																												 services.AddConstant<ILogController>(labels);
																												 services.AddConstant<ILogger<StateMachineScopeManager>>(recorder);

																												 if (allowedByHost)
																												 {
																													 services.Configure(relax);
																												 }
																											 });
		await Start(container, NewMachine(SessionId.FromString("machine-options-relaxed-" + allowedByHost), relax));
		await labels.WaitFor(label: "child-entered", count: 1);

		int[] expected = allowedByHost ? [] : [14909, 14910];

		CollectionAssert.AreEqual(expected, recorder.Records.Where(static record => record.Level == Level.Warning).Select(static record => record.EventId).ToArray());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task IdleTimeoutOfAMachine_InAHostThatKeepsAll_IsToldInTheLog()
	{
		var labels = new Labels();
		var recorder = new LogRecorder<PersistedStateMachineScopeManager>();

		await using var container = CreateContainer(
			KeepsAll, new StateMachinePersistenceTest.TestStorage(), labels, new Witness(), new SchedulerClock(),
			services => services.AddConstant<ILogger<PersistedStateMachineScopeManager>>(recorder));
		await StartHost(container);
		await Start(container, NewMachine(SessionId.FromString("machine-options-idle-keeps-all"), static options => options.SuspendOnIdleTimeout = TimeSpan.FromHours(3)));
		await labels.WaitFor(label: "child-entered", count: 1);

		var record = recorder.Records.Single(static record => record.Level == Level.Warning);

		Assert.AreEqual(expected: 15410, record.EventId);
	}

	private static StateMachineClass NewMachine(SessionId sessionId, Action<Options> configure)
	{
		var stateMachineClass = new ScxmlStringStateMachine(ParentWithChild) { SessionId = sessionId };
		stateMachineClass.Configure(configure);

		return stateMachineClass;
	}

	private static async Task<IPersistedStateMachineHost> StartHost(Container container)
	{
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		return host;
	}

	private static async Task<StateMachineResult> Start(Container container, StateMachineClass stateMachineClass) =>
		await (await container.GetRequiredService<IStateMachineScopeManager>()).Start(stateMachineClass, SecurityContext.Standard);

	private static async Task Send(Container container, SessionId sessionId, string name) =>
		await (await container.GetRequiredService<IStateMachineDispatcher>()).Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

	private static Container CreateContainer(string hostKind,
											 IStorageProvider storage,
											 Labels labels,
											 Witness witness,
											 SchedulerClock clock,
											 Action<IServiceCollection>? configure = null)
	{
		Action<IServiceCollection> addServices = services =>
												 {
													 services.AddModule<StateMachineOptionsModule>();
													 services.Configure<Options>(options =>
																				 {
																					 options.PersistenceLevel = PersistenceLevel.StableState;
																					 options.SuspendOnIdleTimeout = hostKind == OnDemand ? HostIdleTimeout : Timeout.InfiniteTimeSpan;
																				 });
													 services.AddConstant(storage);
													 services.AddConstant<ILogController>(labels);
													 services.AddConstant<TimeProvider>(clock);
													 services.AddConstant(witness);
													 services.AddImplementation<OptionsReporter>().For<INotifyStateChanged>();
													 configure?.Invoke(services);
												 };

		return hostKind == OnDemand
			? Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(addServices)
			: Container.Create<StateMachineProcessorModule, PersistenceModule>(addServices);
	}

	/// <summary>The first read of what a root keeps waits until it is released.</summary>
	private sealed class HeldRootStorage(IStorageProvider inner) : IStorageProvider
	{
		private readonly TaskCompletionSource _firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private int _reads;

		public Task FirstRead => _firstRead.Task;

		public int Reads => Volatile.Read(ref _reads);

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			if (key == "sec" && Interlocked.Increment(ref _reads) == 1)
			{
				_firstRead.SetResult();

				await _released.Task;
			}

			return await inner.GetTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion

		public void Release() => _released.SetResult();
	}

	/// <summary>The options each machine runs with, as the services of its scope tell them.</summary>
	private sealed class Witness
	{
		private readonly Signal _changed = new();

		private readonly ConcurrentDictionary<bool, string> _seen = new();

		public void Add(bool isRoot, string options)
		{
			_seen[isRoot] = options;
			_changed.Raise();
		}

		public Task WaitForBoth() => _changed.WaitFor(() => _seen.Count == 2, () => $"options of the root and of the invoked machine. Seen: {_seen.Count}");

		public void AssertSeen(bool isRoot, string options) => Assert.AreEqual(options, _seen[isRoot]);
	}

	[InstantiatedByIoC]
	private sealed class OptionsReporter : INotifyStateChanged
	{
		public required Witness Witness { private get; [SetByIoC] init; }

		public required IParentStateMachineSessionId? Parent { private get; [SetByIoC] init; }

		public required IPersistenceOptions PersistenceOptions { private get; [SetByIoC] init; }

		public required IUnhandledErrorBehaviour UnhandledErrorBehaviour { private get; [SetByIoC] init; }

		public required IXIncludeOptions XIncludeOptions { private get; [SetByIoC] init; }

		public required IDestroyOnIdleTimeout DestroyOnIdleTimeout { private get; [SetByIoC] init; }

	#region Interface INotifyStateChanged

		public ValueTask OnChanged(StateMachineInterpreterState state)
		{
			Witness.Add(
				Parent is null,
				$"{PersistenceOptions.PersistenceLevel} {UnhandledErrorBehaviour.Behaviour} XInclude={XIncludeOptions.XIncludeAllowed}/{XIncludeOptions.MaxNestingLevel} DestroyOnIdle={DestroyOnIdleTimeout.IdleTimeout}");

			return default;
		}

	#endregion
	}
}
