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

using Xtate.DataModel.Services;

namespace Xtate.Core.Test.UnitTests.DataModel;

/// <summary>A machine may send on what it received: a value read from XML can be written as XML again.</summary>
[TestClass]
public class XmlTypedValueRoundTripDefectTest
{
	[TestMethod]
	[DataRow("""{"value":7}""")]
	[DataRow("""{"value":true}""")]
	[DataRow("""{"value":null}""")]
	public void ValueReadFromXml_IsWrittenAgain(string json)
	{
		var xml = DataModelConverter.ToXml(DataModelConverter.FromJson(json));

		Assert.AreEqual(xml, DataModelConverter.ToXml(DataModelConverter.FromXml(xml)));
	}
}
