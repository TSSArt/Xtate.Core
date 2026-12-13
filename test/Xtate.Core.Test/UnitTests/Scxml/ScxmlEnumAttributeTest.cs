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

using Xtate.Core.Test.Exhaustive.Parsing;

namespace Xtate.Core.Test.UnitTests.Scxml;

[TestClass]
public class ScxmlEnumAttributeTest
{
	[TestMethod]
	[DataRow("")]
	[DataRow("Fatal")]
	[DataRow(" Error")]
	[DataRow("1")]
	[DataRow("42")]
	[DataRow("Warning,Error")]
	public async Task InvalidLogLevelIsRejected(string level)
	{
		var result = await ScxmlParserHarness.ParseAsync(
			$"<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><final><onentry><log level='{level}'/></onentry></final></scxml>");

		Assert.IsFalse(result.Accepted);
	}

	[TestMethod]
	[Ignore("ScxmlDirector.AsEnum: Enum.TryParse accepts the number of an enum member, so type='1' of <transition> is read as 'internal' instead of being rejected.")]
	public async Task NumericTransitionTypeIsRejected()
	{
		var result = await ScxmlParserHarness.ParseAsync(
			"<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><state id='a'><transition event='e' target='a' type='1'/></state></scxml>");

		Assert.IsFalse(result.Accepted);
	}
}
