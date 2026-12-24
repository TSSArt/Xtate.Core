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
using Xtate.StateMachine;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     An external event that a persisted state machine accepted is processed, also when the process stops while the
///     state machine processes it: the state machine resumed by the next process finds the event and processes it.
/// </summary>
[TestClass]
public class ExternalEventCrashDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <transition event="go" target="t"><log label="processing" /></transition>
								       <transition event="probe" target="fin"><log label="probe-in-s" /></transition>
								     </state>
								     <state id="t">
								       <transition event="probe" target="fin"><log label="probe-in-t" /></transition>
								     </state>
								     <final id="fin" />
								   </scxml>
								   """;

	private const string Busy = """
								<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								  <state id="s">
								    <transition event="work" />
								    <transition event="go" target="t"><log label="processing" /></transition>
								    <transition event="probe" target="fin"><log label="probe-in-s" /></transition>
								  </state>
								  <state id="t">
								    <transition event="probe" target="fin"><log label="probe-in-t" /></transition>
								  </state>
								  <final id="fin" />
								</scxml>
								""";

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task EventAcceptedByAWaitingMachine_IsProcessedAfterACrashDuringItsProcessing()
	{
		var sessionId = SessionId.FromString("event-crash-waiting-machine");
		var storage = new CrashStorage();
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Machine, sessionId);
			await host.States.WaitFor(state: "Waiting", count: 1);

			host.Labels.Hold("processing");
			await host.Send(sessionId, name: "go");
			await host.Labels.WaitFor(label: "processing", count: 1);

			// The process stops here: the dispatch of 'go' has returned, its transition is not finished.
			crashed = await storage.Copy();

			host.Labels.Release();
		}

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
		await resumed.Send(sessionId, name: "probe");
		await resumed.States.WaitFor(state: "Completed", count: 1);

		Assert.AreEqual(expected: "processing, probe-in-t", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task EventStoredWhileTheMachineWasBusy_IsProcessedAfterACrashDuringItsProcessing()
	{
		var sessionId = SessionId.FromString("event-crash-busy-machine");
		var storage = new CrashStorage();
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Busy, sessionId);
			await host.States.WaitFor(state: "Waiting", count: 1);

			// The state machine is busy with 'work' when 'go' arrives, so 'go' is stored in the queue.
			host.Labels.Hold("processing");
			host.States.Hold("Proceed");
			await host.Send(sessionId, name: "work");
			await host.States.WaitFor(state: "Proceed", count: 1);
			await host.Send(sessionId, name: "go");
			host.States.Release();

			await host.Labels.WaitFor(label: "processing", count: 1);

			// The process stops here: the state machine has taken 'go' from the queue, its transition is not finished.
			crashed = await storage.Copy();

			host.Labels.Release();
		}

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
		await resumed.Send(sessionId, name: "probe");
		await resumed.States.WaitFor(state: "Completed", count: 1);

		Assert.AreEqual(expected: "processing, probe-in-t", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task EventProcessedAtAStableState_IsNotProcessedAgainAfterTheResume()
	{
		var sessionId = SessionId.FromString("event-crash-processed-event");
		var storage = new CrashStorage();
		CrashStorage crashed;

		await using (var host = new PersistedTestHost(storage))
		{
			await host.Start(Machine, sessionId);
			await host.States.WaitFor(state: "Waiting", count: 1);

			await host.Send(sessionId, name: "go");
			await host.Labels.WaitFor(label: "processing", count: 1);
			await host.States.WaitFor(state: "Waiting", count: 2);

			// The process stops here: 'go' is processed and the machine waits again.
			crashed = await storage.Copy();
		}

		await using var resumed = new PersistedTestHost(crashed);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
		await resumed.Send(sessionId, name: "probe");
		await resumed.States.WaitFor(state: "Completed", count: 1);

		Assert.AreEqual(expected: "probe-in-t", resumed.Labels.ToString());
	}
}
