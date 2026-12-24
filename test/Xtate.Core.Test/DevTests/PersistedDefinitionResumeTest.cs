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
///     A resumed state machine runs from the definition that was stored when it was started. The definition has every
///     element the state machine uses: what was not executed before the suspend is executed after the resume as written.
/// </summary>
[TestClass]
public class PersistedDefinitionResumeTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="xpath" initial="idle">
								     <datamodel>
								       <data id="n" expr="2" />
								     </datamodel>
								     <state id="idle">
								       <transition event="go" target="par" />
								     </state>
								     <parallel id="par">
								       <onentry><log label="par" /></onentry>
								       <onexit><log label="par-exit" /></onexit>
								       <state id="r1" initial="r1a">
								         <state id="r1a">
								           <onentry>
								             <if cond="$n = 1"><log label="if" /><elseif cond="$n = 2" /><log label="elseif" /><else /><log label="else" /></if>
								             <raise event="raised" />
								           </onentry>
								           <transition event="raised" target="r1f"><assign location="$n" expr="$n + 1" /><log label="raised" /></transition>
								         </state>
								         <final id="r1f" />
								       </state>
								       <state id="r2" initial="r2a">
								         <state id="r2a">
								           <onentry><send event="sent" target="#_internal" /></onentry>
								           <transition event="sent" target="r2f"><log label="sent" /></transition>
								         </state>
								         <final id="r2f" />
								       </state>
								       <transition event="done.state.par" cond="$n = 3" target="fin"><log label="done" /></transition>
								     </parallel>
								     <final id="fin">
								       <donedata><content>result</content></donedata>
								     </final>
								   </scxml>
								   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineSuspendedBeforeItsWork_DoesTheWorkAsWrittenAfterTheResume()
	{
		var sessionId = SessionId.FromString("definition-resume");
		var storage = new CrashStorage();

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(Machine, sessionId);
			await host.States.WaitFor(state: "Waiting", count: 1);
			await host.Suspend(result);

			Assert.AreEqual(expected: "", host.Labels.ToString());
		}

		await using var resumed = new PersistedTestHost(storage);
		await resumed.Resume();
		await resumed.Send(sessionId, name: "go");
		await resumed.States.WaitFor(state: "Completed", count: 1);

		Assert.AreEqual(expected: "par, elseif, raised, sent, par-exit, done", resumed.Labels.ToString());
	}
}
