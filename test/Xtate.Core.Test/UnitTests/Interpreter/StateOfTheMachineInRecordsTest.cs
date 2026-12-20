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

using Xtate.Class;
using Xtate.IoC;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Interpreter;

/// <summary>
///     The active states and the data model are in the records of the state machine itself and of <c>&lt;log&gt;</c>. The
///     other
///     records of a step stand between those and do not repeat them; every record in the scope of the state machine has
///     its name.
/// </summary>
[TestClass]
public class StateOfTheMachineInRecordsTest
{
	private const int StateEnteredEventId = 11007;

	private const int LogElementEventId = 11301;

	private const int SendEventId = 11201;

	private const int SchedulerCancelEventId = 14202;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" name="observed">
								     <state id="working">
								       <onentry>
								         <log label="step"/>
								         <send event="next"/>
								         <cancel sendid="nothing"/>
								       </onentry>
								       <transition target="done"/>
								     </state>
								     <final id="done"/>
								   </scxml>
								   """;

	[TestMethod]
	public async Task RecordOfTheInterpreter_HasTheNameTheActiveStatesAndTheDataModel()
	{
		var record = (await Run()).Entries.First(static entry => entry.EventId == StateEnteredEventId);

		Assert.AreEqual(expected: "observed", Value(record, name: "StateMachineName"));
		Assert.IsNotNull(Value(record, name: "ActiveStates"));
		Assert.IsNotNull(Value(record, name: "DataModel"));
	}

	[TestMethod]
	public async Task RecordOfTheLogElement_HasTheNameTheActiveStatesAndTheDataModel()
	{
		var record = (await Run()).Single(LogElementEventId);

		Assert.AreEqual(expected: "observed", Value(record, name: "StateMachineName"));
		Assert.AreEqual(expected: "[working]", Value(record, name: "ActiveStates")?.ToString());
		Assert.IsNotNull(Value(record, name: "DataModel"));
	}

	[TestMethod]
	[DataRow(SendEventId, DisplayName = "<send> of the event controller")]
	[DataRow(SchedulerCancelEventId, DisplayName = "<cancel> of the event scheduler")]
	public async Task OtherRecordOfAStep_HasTheNameButNotTheState(int eventId)
	{
		var record = (await Run()).Single(eventId);

		Assert.AreEqual(expected: "observed", Value(record, name: "StateMachineName"));
		Assert.DoesNotContain(static parameter => parameter.Name == "ActiveStates", record.Parameters);
		Assert.DoesNotContain(static parameter => parameter.Name == "DataModel", record.Parameters);
	}

	private static object? Value(RecordingLog.Entry record, string name) => record.Parameters.SingleOrDefault(parameter => parameter.Name == name).Value;

	private static async Task<RecordingLog> Run()
	{
		var log = new RecordingLog();

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(log));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new ScxmlStringStateMachine(Machine), SecurityContext.Standard);

		return log;
	}
}
