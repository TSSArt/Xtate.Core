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

using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.Persistence;
using Xtate.StateMachine;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A state machine persisted with <see cref="PersistenceLevel.StableState" /> is kept as it is when it waits for an
///     event. A host that is started over the storage, after a suspend or after a crash, has the state machine in the same
///     active states, with the same data, history and invoked state machines, and enters or initializes nothing again.
/// </summary>
[TestClass]
public class StableStateResumeTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="xpath" initial="p">
								     <datamodel>
								       <data id="n" expr="0" />
								     </datamodel>
								     <state id="p" initial="c1">
								       <history id="h" type="shallow"><transition target="c1" /></history>
								       <onentry><log label="p" /></onentry>
								       <state id="c1">
								         <onentry><log label="c1" /></onentry>
								         <transition event="next" target="c2"><assign location="$n" expr="$n + 1" /></transition>
								       </state>
								       <state id="c2">
								         <onentry><log label="c2" /></onentry>
								         <transition event="leave" target="out" />
								       </state>
								     </state>
								     <state id="out">
								       <onentry><log label="out" /></onentry>
								       <transition event="check" cond="$n = 1"><log label="n-is-1" /></transition>
								       <transition event="check"><log label="n-is-not-1" /></transition>
								       <transition event="work" target="t"><assign location="$n" expr="$n + 10" /><log label="working" /></transition>
								       <transition event="back" target="h" />
								     </state>
								     <state id="t">
								       <onentry><log label="t" /></onentry>
								       <transition event="check" cond="$n = 11"><log label="n-is-11" /></transition>
								       <transition event="check"><log label="n-is-not-11" /></transition>
								       <transition event="finish" target="fin" />
								     </state>
								     <final id="fin">
								       <onentry><log label="fin" /></onentry>
								     </final>
								   </scxml>
								   """;

	private const string Parent = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
								    <state id="a">
								      <onentry><log label="a" /></onentry>
								      <invoke id="c" type="scxml">
								        <content>
								          <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
								            <state id="w">
								              <onentry><log label="child" /></onentry>
								              <transition event="ping"><send event="pong" target="#_parent" /></transition>
								              <transition event="stop" target="done" />
								            </state>
								            <final id="done" />
								          </scxml>
								        </content>
								      </invoke>
								      <transition event="go"><send event="ping" target="#_c" /></transition>
								      <transition event="pong"><log label="pong" /></transition>
								      <transition event="end"><send event="stop" target="#_c" /></transition>
								      <transition event="done.invoke.c" target="fin" />
								    </state>
								    <final id="fin">
								      <onentry><log label="fin" /></onentry>
								    </final>
								  </scxml>
								  """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task SuspendedMachine_ResumesInTheSameStatesWithItsDataAndHistory()
	{
		var sessionId = SessionId.FromString("stable-state-suspend");
		var storage = new CrashStorage();

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(Machine, sessionId);
			await DriveToOut(host, sessionId);

			Assert.AreEqual(expected: "p, c1, c2, out", host.Labels.ToString());

			await host.Suspend(result);
		}

		await using var resumed = new PersistedTestHost(storage);
		await resumed.Resume();

		await AssertGoesOnFromOut(resumed, sessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineOfACrashedHost_ResumesInTheSameStatesWithItsDataAndHistory()
	{
		var sessionId = SessionId.FromString("stable-state-crash");
		var storage = new CrashStorage();
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Machine, sessionId);
			await DriveToOut(host, sessionId);
			await host.States.WaitForWaiting(machines: 1);

			// The process stops here, while the state machine waits for an event: nothing is told to it.
			crashed = await storage.Copy();
		}

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();

		await AssertGoesOnFromOut(resumed, sessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task HostCrashedInTheMiddleOfAMacrostep_ResumesTheMachineAsItWasInItsLastStableState()
	{
		var sessionId = SessionId.FromString("stable-state-crash-in-macrostep");
		var storage = new CrashStorage();
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Machine, sessionId);
			await DriveToOut(host, sessionId);
			await host.States.WaitForWaiting(machines: 1);

			host.Labels.Hold("working");
			await host.Send(sessionId, name: "work");
			await host.Labels.WaitFor(label: "working", count: 1);

			// The process stops here: the transition has changed the data and has not finished.
			crashed = await storage.Copy();

			host.Labels.Release();
		}

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();

		// The state machine is in 'out' with the data of its last stable state: what the unfinished transition did is not kept.
		// The transition runs once after the resume, whether its event is still there or is sent again: 't' does not handle 'work'.
		await resumed.Send(sessionId, name: "work");
		await resumed.Send(sessionId, name: "check");
		await resumed.Labels.WaitFor(label: "n-is-11", count: 1);

		Assert.AreEqual(expected: "working, t, n-is-11", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineOfACrashedHost_ResumesWithTheStateMachineItInvoked()
	{
		var sessionId = SessionId.FromString("stable-state-crash-invoke");
		var storage = new CrashStorage();
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Parent, sessionId);
			await host.Labels.WaitFor(label: "child", count: 1);
			await host.Send(sessionId, name: "go");
			await host.Labels.WaitFor(label: "pong", count: 1);
			await host.States.WaitForWaiting(machines: 2);

			Assert.AreEqual(expected: "a, child, pong", host.Labels.ToString());

			// The process stops here, while both state machines wait for an event.
			crashed = await storage.Copy();
		}

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();
		await resumed.Send(sessionId, name: "go");
		await resumed.Labels.WaitFor(label: "pong", count: 1);
		await resumed.Send(sessionId, name: "end");
		await resumed.Labels.WaitFor(label: "fin", count: 1);

		// Neither state machine entered its state again, and the invoked one was not started again.
		Assert.AreEqual(expected: "pong, fin", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task CompletedMachine_RemovesItsStorageAndLeavesTheOtherMachineResumable()
	{
		var completed = SessionId.FromString("stable-state-completed");
		var kept = SessionId.FromString("stable-state-kept");
		var storage = new CrashStorage();

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Machine, completed);
			var keptResult = await host.Start(Machine, kept);
			await DriveToOut(host, completed, machines: 2);
			await DriveToOut(host, kept, machines: 2);

			await host.Send(completed, name: "work");
			await host.Labels.WaitFor(label: "t", count: 1);
			await host.Send(completed, name: "finish");
			await host.Labels.WaitFor(label: "fin", count: 1);
			await storage.WaitForRemoval("sm-" + completed);

			Assert.IsTrue(storage.ContainsPartition("sm-" + kept));

			await host.Suspend(keptResult);
		}

		await using var resumed = new PersistedTestHost(storage);
		await resumed.Resume();

		await resumed.States.WaitFor(state: "Waiting", count: 1);

		Assert.AreEqual(expected: 1, resumed.States.Count("Accepted"), message: "Only the state machine that did not complete is resumed.");

		await AssertGoesOnFromOut(resumed, kept);
	}

	/// <summary>next: c1 -> c2 and n = 1; leave: p is exited with c2 recorded in its history.</summary>
	private static async Task DriveToOut(PersistedTestHost host, SessionId sessionId, int machines = 1)
	{
		var c2 = host.Labels.Count("c2");
		var outCount = host.Labels.Count("out");

		await host.Labels.WaitFor(label: "c1", machines);
		await host.Send(sessionId, name: "next");
		await host.Labels.WaitFor(label: "c2", c2 + 1);
		await host.Send(sessionId, name: "leave");
		await host.Labels.WaitFor(label: "out", outCount + 1);
	}

	/// <summary>
	///     The resumed state machine is in 'out' (only 'out' handles 'check'), has n = 1, enters c2 through the history, and
	///     has logged nothing before: no state was entered again and the data were not initialized again.
	/// </summary>
	private static async Task AssertGoesOnFromOut(PersistedTestHost resumed, SessionId sessionId)
	{
		await resumed.Send(sessionId, name: "check");
		await resumed.Labels.WaitFor(label: "n-is-1", count: 1);
		await resumed.Send(sessionId, name: "back");
		await resumed.Labels.WaitFor(label: "c2", count: 1);
		await resumed.Send(sessionId, name: "leave");
		await resumed.Labels.WaitFor(label: "out", count: 1);
		await resumed.Send(sessionId, name: "work");
		await resumed.Send(sessionId, name: "check");
		await resumed.Labels.WaitFor(label: "n-is-11", count: 1);
		await resumed.Send(sessionId, name: "finish");
		await resumed.States.WaitFor(state: "Completed", count: 1);

		Assert.AreEqual(expected: "n-is-1, p, c2, out, working, t, n-is-11, fin", resumed.Labels.ToString());
	}
}
