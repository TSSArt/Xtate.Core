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
///     An &lt;invoke type="scxml"&gt; runs the child machine written inside &lt;content&gt;, whether it is written as
///     child
///     elements, as escaped text or as a CDATA section.
/// </summary>
[TestClass]
public class InlineContentInvokeIntegrationTest
{
	private const string ChildScxml =
		"""<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="sending"><state id="sending"><onentry><send event="from.child" target="#_parent"/></onentry></state></scxml>""";

	private static string EscapedChildScxml => ChildScxml.Replace(oldValue: "<", newValue: "&lt;").Replace(oldValue: ">", newValue: "&gt;");

	private static async Task<string?> RunParent(string content)
	{
		var parentScxml = $"""
						   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="waiting">
						     <state id="waiting">
						       <invoke id="child" type="scxml">
						         <content>{content}</content>
						       </invoke>
						       <transition event="from.child" target="passed"/>
						       <transition event="done.invoke error.invoke" target="failed"/>
						     </state>
						     <final id="passed">
						       <donedata><content>passed</content></donedata>
						     </final>
						     <final id="failed">
						       <donedata><content>failed</content></donedata>
						     </final>
						   </scxml>
						   """;

		await using var container = Container.Create<StateMachineProcessorModule>();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Execute(new ScxmlStringStateMachine(parentScxml), SecurityContext.Standard);

		return result.AsStringOrDefault();
	}

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsElements_Runs() => Assert.AreEqual(expected: "passed", await RunParent(ChildScxml));

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsEscapedText_Runs() => Assert.AreEqual(expected: "passed", await RunParent(EscapedChildScxml));

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsEscapedTextWithSurroundingWhitespace_Runs() => Assert.AreEqual(expected: "passed", await RunParent("\n    " + EscapedChildScxml + "\n  "));

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsCData_Runs() => Assert.AreEqual(expected: "passed", await RunParent("<![CDATA[" + ChildScxml + "]]>"));

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsCDataAfterComment_Runs() => Assert.AreEqual(expected: "passed", await RunParent("<!-- child --><![CDATA[" + ChildScxml + "]]>"));

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsTextMixedWithElements_FailsTheInvoke() => Assert.AreEqual(expected: "failed", await RunParent("text" + ChildScxml));

	[TestMethod]
	[Timeout(10000)]
	public async Task ChildWrittenAsTextThatIsNotScxml_FailsTheInvoke() => Assert.AreEqual(expected: "failed", await RunParent("not a state machine"));
}
