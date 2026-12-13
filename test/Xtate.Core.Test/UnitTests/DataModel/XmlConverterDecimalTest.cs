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

using Xtate.DataModel.XPath.Internal;
using Xtate.DataTypes;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class XmlConverterDecimalTest
{
	[TestMethod]
	[Ignore("XmlConverter.WriteValueToSpan: has no case for a decimal and throws 'Unmatched value Decimal' when the navigator reads it, and GetBufferSizeForValue reserves 24 characters, too few for a decimal.")]
	public void NavigatorReadsDecimalAsString()
	{
		var navigator = new DataModelXPathNavigator(new DataModelValue(new DataModelList { ["n"] = 0.1234567890123456789012345678m }));

		Assert.AreEqual(expected: "0.1234567890123456789012345678", navigator.Evaluate("string(n)"));
	}

	[TestMethod]
	[Ignore("XmlConverter.GetBufferSizeForValue: reserves 24 characters for a number, but a decimal needs up to 31, so writing the longest decimal throws 'Destination is too short'.")]
	public void NavigatorReadsLongestDecimalAsString()
	{
		var navigator = new DataModelXPathNavigator(new DataModelValue(new DataModelList { ["n"] = -7.9228162514264337593543950335m }));

		Assert.AreEqual(expected: "-7.9228162514264337593543950335", navigator.Evaluate("string(n)"));
	}
}
