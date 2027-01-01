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

using System.IO;
using System.Threading;
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     The last stable state that is intact on disk survives a failure to write the next one: the state machine can be
///     resumed in it, and the event whose processing was not written is processed again.
/// </summary>
[TestClass]
public class ContextCheckPointFailureDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <transition event="go" target="t" />
								       <transition event="probe" target="fin"><log label="probe-in-s" /></transition>
								     </state>
								     <state id="t">
								       <transition event="probe" target="fin"><log label="probe-in-t" /></transition>
								     </state>
								     <final id="fin" />
								   </scxml>
								   """;

	/// <summary>The parent tells its child each <c>go</c>; the child tells whether it is still where it was.</summary>
	internal const string ParentWithChild = """
											<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
											  <state id="a">
											    <invoke id="c" type="scxml">
											      <content>
											        <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="first">
											          <state id="first">
											            <transition event="ping" target="second"><log label="child-first" /></transition>
											          </state>
											          <state id="second">
											            <transition event="ping"><log label="child-second" /></transition>
											          </state>
											        </scxml>
											      </content>
											    </invoke>
											    <transition event="go"><send event="ping" target="#_c" /></transition>
											    <transition event="touch"><log label="touch" /></transition>
											    <transition event="error"><log label="error" /></transition>
											  </state>
											</scxml>
											""";

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task ContextCheckPointFails_MachineResumesInThePreviousStableStateAndProcessesTheEventAgain()
	{
		var sessionId = SessionId.FromString("context-checkpoint-failure");
		var storage = new FailingMachineStorage(new CrashStorage());
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(Machine, sessionId);
			await host.States.WaitFor(state: "Waiting", count: 1);

			storage.FailNextContextCheckPoint();
			await host.Send(sessionId, name: "go");

			await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await result.GetResult());

			// The process stops here.
			crashed = await storage.Copy();
		}

		Assert.IsTrue(crashed.ContainsPartition("sm-" + sessionId), message: "The storage of the state machine, with its first stable state, is removed.");

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
		await resumed.Send(sessionId, name: "probe");
		await resumed.States.WaitFor(state: "Completed", count: 1);

		// The machine is resumed in 's', and 'go' is still in its queue: it takes the machine to 't' before 'probe'.
		Assert.AreEqual(expected: "probe-in-t", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task ContextCheckPointFailsWhileAnInvokeRuns_TheInvokeRunsAgainAfterTheResume()
	{
		const string invoking = $"""
								 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								   <state id="s">
								     <invoke id="work" type="{WorkService.ServiceType}" />
								     <transition event="go" target="t" />
								     <transition event="error"><log label="error" /></transition>
								   </state>
								   <state id="t" />
								 </scxml>
								 """;

		var sessionId = SessionId.FromString("context-checkpoint-failure-invoke");
		var storage = new FailingMachineStorage(new CrashStorage());
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage, configure: WorkService.Register))
		{
			var result = await host.Start(invoking, sessionId);
			await host.Labels.WaitFor(label: "work-run", count: 1);
			await host.States.WaitFor(state: "Waiting", count: 1);

			storage.FailNextContextCheckPoint();
			await host.Send(sessionId, name: "ping");

			await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await result.GetResult());

			crashed = await storage.Copy();
		}

		await using var resumed = new PersistedTestHost(crashed, configure: WorkService.Register);
		await resumed.Resume();
		await resumed.Labels.WaitFor(label: "work-run", count: 1);

		Assert.AreEqual(expected: "work-restore, work-run", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task CheckPointFailsWhileTheDestroyedMachineExits_NothingIsKept()
	{
		const string exiting = """
							   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
							     <state id="s">
							       <onexit><log label="s-exit" /></onexit>
							     </state>
							   </scxml>
							   """;

		var sessionId = SessionId.FromString("context-checkpoint-failure-destroy");
		var crashStorage = new CrashStorage();
		var storage = new FailingMachineStorage(crashStorage);
		await using var host = new PersistedTestHost(storage, PersistenceLevel.ExecutableAction);
		var result = await host.Start(exiting, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 1);

		storage.FailNextContextCheckPoint();
		var dispatcher = await host.GetService<IStateMachineDispatcher>();
		var destroy = dispatcher.Destroy(sessionId).AsTask();

		// The machine ends with the failure of the check point, as a destroyed machine whose exit fails.
		await Assert.ThrowsExactlyAsync<IOException>(async () => await result.GetResult());
		await Assert.ThrowsExactlyAsync<IOException>(() => destroy);
		await crashStorage.WaitForRemoval("sm-" + sessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task CheckPointOfAnInvokedMachineFails_ItsParentGetsTheErrorAndNothingOfItIsKept()
	{
		const string parent = """
							  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
							    <state id="a">
							      <invoke id="c" type="scxml">
							        <content>
							          <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
							            <state id="w">
							              <transition event="ping" target="x" />
							            </state>
							            <state id="x" />
							          </scxml>
							        </content>
							      </invoke>
							      <transition event="go"><send event="ping" target="#_c" /></transition>
							      <transition event="error.invoke.c" target="fin"><log label="error" /></transition>
							      <transition event="done.invoke.c" target="fin"><log label="done" /></transition>
							    </state>
							    <final id="fin" />
							  </scxml>
							  """;

		var sessionId = SessionId.FromString("context-checkpoint-failure-invoked");
		var crashStorage = new CrashStorage();
		var storage = new FailingMachineStorage(crashStorage);
		await using var host = new PersistedTestHost(storage);
		var result = await host.Start(parent, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 2);

		storage.FailNextContextCheckPointOfAnotherThan(sessionId);
		await host.Send(sessionId, name: "go");
		await result.GetResult();

		Assert.AreEqual(expected: "error", host.Labels.ToString());
		await crashStorage.WaitForRemoval("sm-" + sessionId);
		Assert.IsFalse(crashStorage.ContainsAnyPartitionOtherThan("host"), message: "Storage of the invoked state machine is kept.");
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task ShrinkFails_MachineGoesOn()
	{
		var sessionId = SessionId.FromString("context-shrink-failure");
		var storage = new FailingMachineStorage(new CrashStorage());
		await using var host = new PersistedTestHost(storage);
		var result = await host.Start(Machine, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 1);

		storage.FailNextContextShrink();
		await host.Send(sessionId, name: "go");
		await host.States.WaitFor(state: "Waiting", count: 2);
		await host.Send(sessionId, name: "probe");
		await result.GetResult();

		Assert.AreEqual(expected: "probe-in-t", host.Labels.ToString());
	}

	/// <summary>
	///     A destroy is an order to end the machine: a failure that comes after it does not leave the machine to a
	///     resume.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task CheckPointFailsAfterTheDestroyWasRequested_TheMachineExitsAndNothingIsKept()
	{
		const string busy = """
							<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
							  <state id="s">
							    <onexit><log label="s-exit" /></onexit>
							    <transition event="go"><log label="busy" /></transition>
							  </state>
							</scxml>
							""";

		var sessionId = SessionId.FromString("context-checkpoint-failure-after-destroy");
		var crashStorage = new CrashStorage();
		var storage = new FailingMachineStorage(crashStorage);
		await using var host = new PersistedTestHost(storage, PersistenceLevel.ExecutableAction);
		var result = await host.Start(busy, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 1);

		host.Labels.Hold("busy");
		await host.Send(sessionId, name: "go");
		await host.Labels.WaitFor(label: "busy", count: 1);

		var dispatcher = await host.GetService<IStateMachineDispatcher>();
		var destroy = dispatcher.Destroy(sessionId).AsTask();
		storage.FailNextContextCheckPoint();
		host.Labels.Release();

		await destroy;
		await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		await crashStorage.WaitForRemoval("sm-" + sessionId);
		Assert.AreEqual(expected: "busy, s-exit", host.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task CheckPointOfAParentFails_TheMachineItInvokedGoesOnAfterTheResume()
	{
		var sessionId = SessionId.FromString("context-checkpoint-failure-parent");
		var storage = new FailingMachineStorage(new CrashStorage());
		CrashStorage kept;

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(ParentWithChild, sessionId);
			await host.Send(sessionId, name: "go");
			await host.Labels.WaitFor(label: "child-first", count: 1);
			await host.States.WaitForWaiting(2);

			storage.FailNextContextCheckPointOf(sessionId);
			await host.Send(sessionId, name: "touch");
			await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await result.GetResult());
			await (await host.GetService<IPersistedStateMachineScopeManager>()).SuspendAll();

			kept = await storage.Copy();
		}

		await using var resumed = new PersistedTestHost(kept);
		await resumed.Resume();
		await resumed.Labels.WaitFor(label: "touch", count: 1);
		await resumed.Send(sessionId, name: "go");
		await resumed.Labels.WaitForAny("child-first", "child-second", "error");

		Assert.AreEqual(expected: "touch, child-second", resumed.Labels.ToString());
	}

	/// <summary>The storage fails for longer: the invoked machine cannot write what it did meanwhile either.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task CheckPointsOfAParentAndOfTheMachineItInvokedFail_BothGoOnAfterTheResume()
	{
		var sessionId = SessionId.FromString("context-checkpoint-failure-both");
		var storage = new FailingMachineStorage(new CrashStorage());
		CrashStorage kept;

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(ParentWithChild, sessionId);
			await host.States.WaitForWaiting(2);

			// The child is in the middle of a macrostep when its parent ends.
			host.Labels.Hold("child-first");
			await host.Send(sessionId, name: "go");
			await host.Labels.WaitFor(label: "child-first", count: 1);
			await host.States.WaitForWaiting(1);
			storage.FailNextContextCheckPoint();
			await host.Send(sessionId, name: "touch");
			await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await result.GetResult());

			storage.FailNextContextCheckPoint();
			var suspend = (await host.GetService<IPersistedStateMachineScopeManager>()).SuspendAll().AsTask();
			host.Labels.Release();
			await Assert.ThrowsAsync<Exception>(() => suspend);

			kept = await storage.Copy();
		}

		await using var resumed = new PersistedTestHost(kept);
		await resumed.Resume();
		await resumed.Labels.WaitForAny("child-first", "error");
		await resumed.Labels.WaitFor(label: "touch", count: 1);
		await resumed.Send(sessionId, name: "go");
		await resumed.Labels.WaitForAny("child-second", "error");

		Assert.AreEqual(expected: 0, resumed.Labels.Count("error"));
	}

	/// <summary>The start waits for the invoked machine, which must not wait for the start.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task KeptRootIsStartedAgainWhileTheMachineItInvokedSendsToIt_TheStartEnds()
	{
		const string parent = """
							  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
							    <state id="a">
							      <invoke id="c" type="scxml">
							        <content>
							          <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
							            <state id="w">
							              <transition event="ping"><log label="busy" /><send event="pong" target="#_parent" /></transition>
							              <transition event="error"><log label="refused" /></transition>
							            </state>
							          </scxml>
							        </content>
							      </invoke>
							      <transition event="go"><send event="ping" target="#_c" /></transition>
							      <transition event="touch"><log label="touch" /></transition>
							    </state>
							  </scxml>
							  """;

		var sessionId = SessionId.FromString("context-checkpoint-failure-started-again");
		var storage = new FailingMachineStorage(new CrashStorage());
		await using var host = new PersistedTestHost(storage);
		var result = await host.Start(parent, sessionId);
		await host.States.WaitForWaiting(2);

		host.Labels.Hold("busy");
		await host.Send(sessionId, name: "go");
		await host.Labels.WaitFor(label: "busy", count: 1);
		await host.States.WaitForWaiting(1);
		storage.FailNextContextCheckPoint();
		await host.Send(sessionId, name: "touch");
		await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await result.GetResult());

		var started = host.Start(new ResumedStateMachine(sessionId));
		host.Labels.Release();
		await started;

		await host.Labels.WaitFor(label: "touch", count: 2);
		await (await host.GetService<IPersistedStateMachineScopeManager>()).SuspendAll();
	}

	/// <summary>Works until it is cancelled, and tells in the labels of the host when it is restored and when it runs.</summary>
	[InstantiatedByIoC]
	private sealed class WorkService : ExternalServiceBase, IResumableExternalService
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<WorkService>(ServiceType);

		public const string ServiceType = "urn:test:context-checkpoint-failure";

		public required ILogController Labels { private get; [SetByIoC] init; }

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState() => Labels.Log(Level.Info, message: "work-restore", arguments: default);

	#endregion

		public static void Register(IServiceCollection services)
		{
			services.AddType<WorkService>();
			services.AddImplementation<Provider>().For<IExternalServiceProvider>();
		}

		protected override async ValueTask<DataModelValue> Execute()
		{
			await Labels.Log(Level.Info, message: "work-run", arguments: default);
			await Task.Delay(Timeout.Infinite, DestroyToken);

			return default;
		}
	}
}
