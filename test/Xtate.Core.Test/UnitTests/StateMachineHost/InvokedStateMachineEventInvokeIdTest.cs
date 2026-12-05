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

/// <summary>
///     Only the events a state machine started by &lt;invoke&gt; sends to its parent carry its invoke id: the parent
///     recognizes the events of its invoke, while the machine itself and its own invokes receive the events it sends them.
/// </summary>
[TestClass]
public class InvokedStateMachineEventInvokeIdTest
{
	private static async Task<string?> Execute(string scxml)
	{
		await using var container = Container.Create<StateMachineProcessorModule>();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Execute(new ScxmlStringStateMachine(scxml), SecurityContext.Standard);

		return result.AsStringOrDefault();
	}

	private static string Parent(string childScxml, string finalize = "", string transitions = "") =>
		$"""
		 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="waiting">
		   <state id="waiting">
		     <invoke id="child" type="scxml">
		       <content>{childScxml}</content>
		       {finalize}
		     </invoke>
		     {transitions}
		     <transition event="done.invoke.child" target="passed"/>
		     <transition event="error.invoke.child" target="failed"/>
		     <transition event="error" target="failed"/>
		   </state>
		   <final id="passed"><donedata><content>passed</content></donedata></final>
		   <final id="failed"><donedata><content>failed</content></donedata></final>
		 </scxml>
		 """;

	[TestMethod]
	[Timeout(10000)]
	public async Task DelayedSendToItself_IsReceivedByInvokedMachine()
	{
		const string child = """
							 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="ticking">
							   <state id="ticking">
							     <onentry><send event="tick" delay="10ms"/></onentry>
							     <transition event="tick" target="done"/>
							   </state>
							   <final id="done"/>
							 </scxml>
							 """;

		Assert.AreEqual(expected: "passed", await Execute(Parent(child)));
	}

	[TestMethod]
	[Timeout(10000)]
	public async Task SendToOwnSessionTarget_IsReceivedByInvokedMachine()
	{
		const string child = """
							 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="ticking">
							   <state id="ticking">
							     <onentry><send event="tick" target="#_internal"/><send event="tock"/></onentry>
							     <transition event="tick" target="ticked"/>
							   </state>
							   <state id="ticked">
							     <transition event="tock" target="done"/>
							   </state>
							   <final id="done"/>
							 </scxml>
							 """;

		Assert.AreEqual(expected: "passed", await Execute(Parent(child)));
	}

	[TestMethod]
	[Timeout(10000)]
	public async Task InvokedMachine_SendsToItsOwnInvoke()
	{
		// The middle machine is invoked itself, so its events carry its invoke id; its child must still receive them.
		const string middle = """
							  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="running">
							    <state id="running">
							      <invoke id="grandchild" type="scxml">
							        <content><scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="waiting"><state id="waiting"><onentry><send event="ready" target="#_parent"/></onentry><transition event="ping" target="done"/></state><final id="done"/></scxml></content>
							      </invoke>
							      <transition event="ready"><send event="ping" target="#_grandchild"/></transition>
							      <transition event="done.invoke.grandchild" target="done"/>
							    </state>
							    <final id="done"/>
							  </scxml>
							  """;

		Assert.AreEqual(expected: "passed", await Execute(Parent(middle)));
	}

	[TestMethod]
	[Timeout(10000)]
	public async Task EventOfACancelledInvoke_IsNotTakenForTheNewInvokeWithTheSameId()
	{
		// The first child sends "stale" while its invoke is cancelled; the second invoke has the same id "child". The parent
		// must drop "stale", because it comes from the cancelled invoke, and take "fresh" from the new one.
		const string parent = """
							  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="first">
							    <state id="first">
							      <invoke id="child" type="scxml">
							        <content><scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="running"><state id="running"><onentry><send event="ready" target="#_parent"/></onentry><onexit><send event="stale" target="#_parent"/></onexit></state></scxml></content>
							      </invoke>
							      <transition event="ready" target="second"/>
							    </state>
							    <state id="second">
							      <invoke id="child" type="scxml">
							        <content><scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="running"><state id="running"><onentry><send event="fresh" target="#_parent"/></onentry></state></scxml></content>
							      </invoke>
							      <transition event="stale" target="failed"/>
							      <transition event="fresh" target="passed"/>
							    </state>
							    <final id="passed"><donedata><content>passed</content></donedata></final>
							    <final id="failed"><donedata><content>failed</content></donedata></final>
							  </scxml>
							  """;

		Assert.AreEqual(expected: "passed", await Execute(parent));
	}
}
