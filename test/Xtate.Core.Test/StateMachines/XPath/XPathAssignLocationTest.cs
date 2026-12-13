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

namespace Xtate.Core.Test.StateMachines.XPath;

[TestClass]
public class XPathAssignLocationTest : ScxmlTestRunnerBase
{
	private static string Machine(string location) =>
		$"""
		 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="xpath" initial="start">
		   <datamodel>
		 	<data id="known" expr="'value'"/>
		   </datamodel>
		   <state id="start">
		 	<onentry>
		 	  <assign location="{location}" expr="'new'"/>
		 	  <raise event="after"/>
		 	</onentry>
		 	<transition event="error.execution" target="failed"/>
		 	<transition event="after" target="silent"/>
		   </state>
		   <final id="failed">
		 	<donedata><content>error</content></donedata>
		   </final>
		   <final id="silent">
		 	<donedata><content>silent</content></donedata>
		   </final>
		 </scxml>
		 """;

	[TestMethod]
	[Ignore("XPathEngine.Assign: a location that selects no node is silently skipped; SCXML 5.4 requires error.execution, the machine ends in the 'silent' state.")]
	public Task AssignToMissingChildRaisesExecutionError() => ExecuteTestCase(new ScxmlTestCase(Name: "XPath/AssignToMissingChild", Machine("$known/missing"), ExpectedFinalData: "error"));

	[TestMethod]
	[Ignore("XPathEngine.GetVariable: an unknown variable used as an assign location is created as undefined and assigned; SCXML 5.4 requires error.execution, the machine ends in the 'silent' state.")]
	public Task AssignToUnknownVariableRaisesExecutionError() => ExecuteTestCase(new ScxmlTestCase(Name: "XPath/AssignToUnknownVariable", Machine("$unknown"), ExpectedFinalData: "error"));
}
