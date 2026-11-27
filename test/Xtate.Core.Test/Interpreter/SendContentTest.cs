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

namespace Xtate.Core.Test.Interpreter;

/// <summary>
///     A <c>&lt;send&gt;</c> may name its event (<c>event</c> or <c>eventexpr</c>) and carry <c>&lt;content&gt;</c> (SCXML 1.0,
///     6.2): the content is the data of the named event, whatever the target.
/// </summary>
[TestClass]
public class SendContentTest
{
	private Container _container = null!;

	private IStateMachineScopeManager _stateMachineScopeManager = null!;

	[TestInitialize]
	public async Task Initialize()
	{
		var idle = new Mock<IDestroyOnIdleTimeout>();
		idle.Setup(x => x.IdleTimeout).Returns(TimeSpan.FromMilliseconds(5000));

		_container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant(idle.Object));

		_stateMachineScopeManager = await _container.GetRequiredService<IStateMachineScopeManager>();
	}

	[TestCleanup]
	public async Task Cleanup() => await _container.DisposeAsync();

	private async Task<string?> Execute(string body)
	{
		var scxml = $"""
					 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="xpath" initial="s">
					 {body}
					   <final id="ok"><donedata><content>ok</content></donedata></final>
					   <final id="bad"><donedata><content>bad</content></donedata></final>
					 </scxml>
					 """;

		var result = await _stateMachineScopeManager.Execute(new ScxmlStringStateMachine(scxml), SecurityContext.Standard);

		return result.AsStringOrDefault();
	}

	[TestMethod]
	public async Task EventWithContent_Internal()
	{
		var result = await Execute("""
								   <state id="s">
								     <onentry><send event="x" target="#_internal"><content>hello</content></send></onentry>
								     <transition event="x" cond="$_event/data = 'hello'" target="ok"/>
								     <transition event="*" target="bad"/>
								   </state>
								   """);

		Assert.AreEqual(expected: "ok", result);
	}

	[TestMethod]
	public async Task EventExprWithContentExpr_ToOwnSession()
	{
		var result = await Execute("""
								   <state id="s">
								     <onentry><send eventexpr="'x'" targetexpr="concat('#_scxml_', $_sessionid)"><content expr="'hello'"/></send></onentry>
								     <transition event="x" cond="$_event/data = 'hello'" target="ok"/>
								     <transition event="*" target="bad"/>
								   </state>
								   """);

		Assert.AreEqual(expected: "ok", result);
	}

	[TestMethod]
	public async Task EventWithContent_ToInvokedChild()
	{
		// The child says it is ready, gets the event with content, and ends only when the data arrived unchanged.
		var result = await Execute("""
								   <state id="s">
								     <invoke id="child" type="scxml">
								       <content>
								         <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="xpath" initial="w">
								           <state id="w">
								             <onentry><send event="ready" target="#_parent"/></onentry>
								             <transition event="x" cond="$_event/data = 'hello'" target="got"/>
								             <transition event="x" target="lost"/>
								           </state>
								           <final id="got"><donedata><content>got</content></donedata></final>
								           <final id="lost"><donedata><content>lost</content></donedata></final>
								         </scxml>
								       </content>
								     </invoke>
								     <transition event="ready"><send event="x" target="#_child"><content>hello</content></send></transition>
								     <transition event="done.invoke.child" cond="$_event/data = 'got'" target="ok"/>
								     <transition event="done.invoke.child error.*" target="bad"/>
								   </state>
								   """);

		Assert.AreEqual(expected: "ok", result);
	}

	[TestMethod]
	public async Task EventWithEventExpr_IsStillAnError()
	{
		await Assert.ThrowsAsync<Exception>(() => Execute("""
														  <state id="s">
														    <onentry><send event="x" eventexpr="'x'" target="#_internal"/></onentry>
														    <transition event="x" target="ok"/>
														  </state>
														  """));
	}

	[TestMethod]
	public async Task ContentWithParam_IsStillAnError()
	{
		await Assert.ThrowsAsync<Exception>(() => Execute("""
														  <state id="s">
														    <onentry><send event="x" target="#_internal"><param name="a" expr="1"/><content>hello</content></send></onentry>
														    <transition event="x" target="ok"/>
														  </state>
														  """));
	}
}
