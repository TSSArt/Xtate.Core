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
using Xtate.Interpreter;
using Xtate.Interpreter.DependencyInjection;
using Xtate.Interpreter.Services;
using Xtate.IoC;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

/// <summary>
///     The session id that the log adds to a record (<c>ctx.SessionId</c>) is the one of the state machine in whose scope
///     the
///     record is written: a record written outside the scope of a state machine has none.
/// </summary>
[TestClass]
public class SessionIdOfRecordsTest
{
	private const string ContextSessionId = "SessionId";

	private const string Parent = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								    <state id="parent">
								      <invoke type="scxml" id="child">
								        <content>
								          <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0"><final id="done"/></scxml>
								        </content>
								      </invoke>
								      <transition event="done.invoke" target="done"/>
								    </state>
								    <final id="done"/>
								  </scxml>
								  """;

	[TestMethod]
	public async Task RecordsOfTheScopeManager_HaveNoSessionIdOfTheirOwn()
	{
		var log = await Run();

		var records = log.Entries.Where(static entry => entry.Source == typeof(StateMachineScopeManager)).ToArray();

		Assert.IsNotEmpty(records);

		foreach (var record in records)
		{
			Assert.DoesNotContain(static parameter => parameter.Name == ContextSessionId, record.Parameters, record.Message);
		}
	}

	[TestMethod]
	public async Task RecordsOfAStateMachine_HaveItsSessionId()
	{
		var log = await Run();

		var records = log.Entries.Where(static entry => entry.Source == typeof(StateMachineInterpreter)).ToArray();
		var sessionIds = records.Select(static entry => entry.Parameters.Single(static parameter => parameter.Name == ContextSessionId).Value?.ToString()).Distinct().ToArray();

		CollectionAssert.Contains(sessionIds, element: "parent-session");
		Assert.HasCount(expected: 2, sessionIds, message: "The parent and the machine it invokes.");
	}

	[TestMethod]
	public async Task RecordsOfAnInvoke_HaveTheSessionIdOfTheStateMachineThatInvokes()
	{
		var log = await Run();

		var record = log.Entries.First(static entry => entry.Source == typeof(ExternalServiceScopeManager));

		Assert.AreEqual(expected: "parent-session", record.Parameters.Single(static parameter => parameter.Name == ContextSessionId).Value?.ToString());
	}

	[TestMethod]
	public async Task ScopeWithoutAStateMachine_HasNoSessionId()
	{
		await using var container = Container.Create<StateMachineInterpreterModule>();

		Assert.IsNull(await container.GetService<IStateMachineSessionId>());
	}

	private static async Task<RecordingLog> Run()
	{
		var log = new RecordingLog();

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(log));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new ScxmlStringStateMachine(Parent) { SessionId = SessionId.FromString("parent-session") }, SecurityContext.Standard);

		return log;
	}
}
