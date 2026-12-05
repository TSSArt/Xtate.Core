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
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A state that is entered and left in the same macrostep never starts its invoke (W3C SCXML, 6.4: invokes start at
///     the end of the macrostep, for the states still active). Leaving it has nothing to cancel, and the machine goes on.
/// </summary>
[TestClass]
public class InvokeNeverStartedDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="passing">
								     <state id="passing">
								       <invoke type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="child">
								             <state id="child" />
								           </scxml>
								         </content>
								       </invoke>
								       <transition target="done" />
								     </state>
								     <final id="done" />
								   </scxml>
								   """;

	[TestMethod]
	public async Task LeavingAStateInTheMacrostepThatEnteredIt_CancelsNothing()
	{
		await using var container = Container.Create<StateMachineProcessorModule>();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine), SecurityContext.Standard);

		await result.GetResult();
	}
}
