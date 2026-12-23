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
///     With <see cref="PersistenceLevel.Transition" /> and <see cref="PersistenceLevel.ExecutableAction" /> a state
///     machine checkpoints inside a macrostep. A process that stops right after such a check point and is started again
///     goes on from there: together, the two runs do what one uninterrupted run does.
/// </summary>
[TestClass]
public class PersistenceLevelReplayDefectTest
{
	private const string FinalizedReply = """
										  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
										    <state id="a">
										      <onentry><log label="a" /></onentry>
										      <invoke id="c" type="scxml">
										        <content>
										          <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
										            <state id="w">
										              <onentry><send event="pong" target="#_parent" /></onentry>
										            </state>
										          </scxml>
										        </content>
										        <finalize><log label="finalized" /></finalize>
										      </invoke>
										      <transition event="pong" target="fin" />
										    </state>
										    <final id="fin"><onentry><log label="fin" /></onentry></final>
										  </scxml>
										  """;

	private const string TwoEntryActions = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										     <state id="s">
										       <onentry><log label="a" /></onentry>
										       <onentry><log label="b" /></onentry>
										     </state>
										   </scxml>
										   """;

	private const string TransitionAction = """
											<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
											  <state id="s">
											    <transition target="t"><log label="act" /></transition>
											  </state>
											  <state id="t">
											    <onentry><log label="t" /></onentry>
											  </state>
											</scxml>
											""";

	private const string EndsInFinal = """
									   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									     <state id="s">
									       <transition target="fin" />
									     </state>
									     <final id="fin">
									       <onentry><log label="fin" /></onentry>
									       <onexit><log label="fin-exit" /></onexit>
									     </final>
									   </scxml>
									   """;

	private const string TwoEvents = """
									 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									   <state id="s">
									     <transition event="go" target="t"><log label="act" /></transition>
									   </state>
									   <state id="t">
									     <transition event="end" target="fin"><log label="end" /></transition>
									   </state>
									   <final id="fin"><onentry><log label="fin" /></onentry></final>
									 </scxml>
									 """;

	private const string NestedExit = """
									  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="m">
									    <state id="m" initial="c">
									      <onexit><log label="m1" /></onexit>
									      <onexit><log label="m2" /></onexit>
									      <onexit><log label="m3" /></onexit>
									      <state id="c">
									        <onentry><raise event="leave" /></onentry>
									        <onexit><log label="c1" /></onexit>
									        <onexit><log label="c2" /></onexit>
									        <transition event="leave" target="out" />
									      </state>
									    </state>
									    <state id="out">
									      <onentry><log label="out" /></onentry>
									    </state>
									  </scxml>
									  """;

	private const string History = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
								     <state id="p" initial="c1">
								       <history id="h" type="shallow"><transition target="c1" /></history>
								       <onexit><log label="p-exit" /></onexit>
								       <state id="c1">
								         <onentry><log label="c1" /></onentry>
								         <transition target="c2"><raise event="leave" /></transition>
								       </state>
								       <state id="c2">
								         <onentry><log label="c2" /></onentry>
								         <onexit><log label="c2-exit" /></onexit>
								         <transition event="leave" target="out" />
								       </state>
								     </state>
								     <state id="out">
								       <onentry><log label="out" /></onentry>
								       <transition event="back" target="h" />
								     </state>
								   </scxml>
								   """;

	private const string DoneInParallel = """
										  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="par">
										    <parallel id="par">
										      <state id="r1" initial="f1">
										        <final id="f1" />
										      </state>
										      <state id="r2">
										        <onentry><log label="r2" /></onentry>
										      </state>
										      <transition event="done.state.r1"><log label="done" /></transition>
										    </parallel>
										  </scxml>
										  """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task EntryActionThatWasCheckPointed_IsNotExecutedAgainAfterACrash()
	{
		var sessionId = SessionId.FromString("replay-entry-action");
		var crashed = await RunAndCrashAfter(TwoEntryActions, sessionId, PersistenceLevel.ExecutableAction, observed: "a");

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.ExecutableAction);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);

		Assert.AreEqual(expected: "b", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task TransitionActionThatWasCheckPointed_IsNotExecutedAgainAfterACrash()
	{
		var sessionId = SessionId.FromString("replay-transition-action");
		var crashed = await RunAndCrashAfter(TransitionAction, sessionId, PersistenceLevel.ExecutableAction, observed: "act");

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.ExecutableAction);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);

		Assert.AreEqual(expected: "t", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineThatEnteredItsFinalState_CompletesAfterACrash()
	{
		var sessionId = SessionId.FromString("replay-final-state");
		var crashed = await RunAndCrashAfter(EndsInFinal, sessionId, PersistenceLevel.Transition, observed: "fin");

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.Transition);
		await resumed.Resume();

		Assert.AreEqual(expected: "Completed", await resumed.States.WaitForWaitingOrCompleted(waiting: 1));
		Assert.AreEqual(expected: "fin-exit", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task EventThatArrivesAfterACrash_IsNotSwallowedByTheReplayOfTheEventBefore()
	{
		var sessionId = SessionId.FromString("replay-external-event");
		var crashed = await RunAndCrashAfter(
			TwoEvents, sessionId, PersistenceLevel.Transition, observed: "act", async host =>
																				{
																					await host.States.WaitFor(state: "Waiting", count: 1);
																					await host.Send(sessionId, name: "go");
																					await host.States.WaitFor(state: "Waiting", count: 2);
																				});

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.Transition);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
		await resumed.Send(sessionId, name: "end");

		Assert.AreEqual(expected: "Completed", await resumed.States.WaitForWaitingOrCompleted(waiting: 2));
		Assert.AreEqual(expected: "end, fin", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task ExitHandlerThatDidNotRunBeforeACrash_RunsAfterIt()
	{
		var sessionId = SessionId.FromString("replay-exit-handlers");
		var crashed = await RunAndCrashAfter(NestedExit, sessionId, PersistenceLevel.ExecutableAction, observed: "c1, c2, m1");

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.ExecutableAction);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);

		Assert.AreEqual(expected: "m2, m3, out", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task HistoryRecordedBeforeACrash_IsKeptAfterIt()
	{
		var sessionId = SessionId.FromString("replay-history");
		var crashed = await RunAndCrashAfter(History, sessionId, PersistenceLevel.ExecutableAction, observed: "c1, c2, c2-exit, p-exit");

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.ExecutableAction);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
		await resumed.Send(sessionId, name: "back");
		await resumed.States.WaitFor(state: "Waiting", count: 2);

		Assert.AreEqual(expected: "out, c2", resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task DoneEventRaisedBeforeACrash_IsHandledOnce()
	{
		var sessionId = SessionId.FromString("replay-done-event");
		var crashed = await RunAndCrashAfter(DoneInParallel, sessionId, PersistenceLevel.ExecutableAction, observed: "r2");

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.ExecutableAction);
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);

		Assert.AreEqual(expected: 1, resumed.Labels.Count("done"), resumed.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task EventWhoseFinalizeWasCheckPointed_IsProcessedAfterACrash()
	{
		var sessionId = SessionId.FromString("replay-finalized-event");
		var crashed = await RunAndCrashAfter(
			FinalizedReply, sessionId, PersistenceLevel.ExecutableAction, observed: "a, finalized",
			static host => host.States.WaitFor(state: "Completed", count: 2));

		await using var resumed = new PersistedTestHost(crashed, PersistenceLevel.ExecutableAction);
		await resumed.Resume();

		// The finalize of 'pong' was written, its transition was not: 'pong' is read again, and its finalize is not run again.
		// Both machines complete: the parent in 'fin', and the child that it destroys. A lost 'pong' leaves both waiting.
		await resumed.States.WaitFor(state: "Completed", count: 2);
		Assert.AreEqual(expected: "fin", resumed.Labels.ToString());
	}

	/// <summary>
	///     Runs the state machine until it has nothing to do, and returns what a process started after a crash finds, when
	///     the crash came right after the first check point of the state machine at which it had logged exactly the observed
	///     labels.
	/// </summary>
	private static async Task<CrashStorage> RunAndCrashAfter(string scxml,
															 SessionId sessionId,
															 PersistenceLevel level,
															 string observed,
															 Func<PersistedTestHost, Task>? drive = null)
	{
		var storage = new CrashStorage();

		await using var host = new PersistedTestHost(storage, level);
		var labels = host.Labels;
		storage.CopyAfterEachCheckPointOf("sm-" + sessionId, key: "ctx", labels.ToString);

		await host.Start(scxml, sessionId);

		if (drive is not null)
		{
			await drive(host);
		}
		else
		{
			await host.States.WaitForWaitingOrCompleted(waiting: 1);
		}

		return storage.CopyTakenWhen(observed);
	}
}
