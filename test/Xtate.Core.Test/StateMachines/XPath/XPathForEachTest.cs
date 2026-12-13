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
public class XPathForEachTest : ScxmlTestRunnerBase
{
	private static string Machine(string item, string donedata, string data = "") =>
		$"""
		 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="xpath" initial="start">
		   <datamodel>
		 	<data id="items"><i xmlns="">a</i><i xmlns="">b</i></data>
		 	<data id="last" expr="'none'"/>
		 	{data}
		   </datamodel>
		   <state id="start">
		 	<onentry>
		 	  <foreach array="$items/i" item="{item}">
		 		<assign location="$last" expr="string($entry)"/>
		 	  </foreach>
		 	  <raise event="after"/>
		 	</onentry>
		 	<transition event="error.execution" target="failed"/>
		 	<transition event="after" target="done"/>
		   </state>
		   <final id="failed">
		 	<donedata><content>error</content></donedata>
		   </final>
		   <final id="done">
		 	<donedata><content expr="{donedata}"/></donedata>
		   </final>
		 </scxml>
		 """;

	[TestMethod]
	public Task ItemIsAvailableInTheBody() => ExecuteTestCase(new ScxmlTestCase(Name: "XPath/ForEachItem", Machine(item: "$entry", donedata: "string($last)"), ExpectedFinalData: "b"));

	[TestMethod]
	public Task ItemNamedWithoutSignIsAvailableInTheBody() => ExecuteTestCase(new ScxmlTestCase(Name: "XPath/ForEachPlainItem", Machine(item: "entry", donedata: "string($last)"), ExpectedFinalData: "b"));

	[TestMethod]
	public Task NewItemStaysDeclaredAfterTheLoop() => ExecuteTestCase(new ScxmlTestCase(Name: "XPath/ForEachNewItem", Machine(item: "$entry", donedata: "string($entry)"), ExpectedFinalData: "b"));

	[TestMethod]
	public Task ExistingDataIsUsedAsTheItem() =>
		ExecuteTestCase(
			new ScxmlTestCase(Name: "XPath/ForEachExistingItem", Machine(item: "$entry", donedata: "string($entry)", data: """<data id="entry" expr="'old'"/>"""), ExpectedFinalData: "b"));
}
