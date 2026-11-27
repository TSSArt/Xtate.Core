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

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class ParentEventDispatchIntegrationTest
{
	[TestMethod]
	[Timeout(10000)]
	public async Task InvokedScxmlSendToParentReachesParentStateMachine()
	{
		const string parentScxml = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="waiting">
								     <state id="waiting">
								       <invoke id="child" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="sending">
								             <state id="sending">
								               <onentry>
								                 <send event="from.child" target="#_parent"/>
								               </onentry>
								             </state>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="from.child" target="passed"/>
								     </state>
								     <final id="passed">
								       <donedata><content>parent-received-child-event</content></donedata>
								     </final>
								   </scxml>
								   """;

		await using var container = Container.Create<StateMachineProcessorModule>();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Execute(new ScxmlStringStateMachine(parentScxml), SecurityContext.Standard);

		Assert.AreEqual(expected: "parent-received-child-event", result.AsString());
	}
}
