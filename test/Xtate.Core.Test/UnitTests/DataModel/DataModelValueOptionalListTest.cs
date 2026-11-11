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
using Xtate.DataTypes;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataModelValueOptionalListTest
{
	private static DataModelValue Lazy(DataModelValue value)
	{
		var lazy = new Mock<ILazyValue>();
		lazy.Setup(l => l.Value).Returns(value);

		return new DataModelValue(lazy.Object);
	}

	[TestMethod]
	public void AsOptionalObject_Object_ReturnsList()
	{
		var value = DataModelConverter.FromJson("""{"a":1}""");

		Assert.AreSame(value.AsList(), value.AsOptionalObject());
	}

	[TestMethod]
	public void AsOptionalObject_MissingOrNull_ReturnsEmptyObject()
	{
		Assert.AreSame(DataModelList.EmptyObjectMetaType, DataModelValue.Undefined.AsOptionalObject());
		Assert.AreSame(DataModelList.EmptyObjectMetaType, DataModelValue.Null.AsOptionalObject());
		Assert.AreSame(DataModelList.EmptyObjectMetaType, new DataModelValue((DataModelList?)null).AsOptionalObject());
	}

	[TestMethod]
	public void AsOptionalObject_EmptyResult_ReadsMissingProperties()
	{
		var obj = DataModelValue.Undefined.AsOptionalObject();

		Assert.IsTrue(obj.IsObjectMetaType);
		Assert.AreEqual(expected: 0, obj.Count);
		Assert.IsTrue(obj["a"].IsUndefined);
	}

	[TestMethod]
	[DataRow("""[]""")]
	[DataRow("""[1]""")]
	[DataRow("""5""")]
	[DataRow("\"text\"")]
	[DataRow("""true""")]
	public void AsOptionalObject_OtherKind_Throws(string json)
	{
		var value = DataModelConverter.FromJson(json);

		Assert.ThrowsExactly<InvalidCastException>(() => value.AsOptionalObject());
	}

	[TestMethod]
	public void AsOptionalObject_ListWithoutMetaType_Throws()
	{
		DataModelValue value = new DataModelList { { "a", 1 } };

		Assert.ThrowsExactly<InvalidCastException>(() => value.AsOptionalObject());
	}

	[TestMethod]
	public void AsOptionalObject_LazyValue_IsResolved()
	{
		var obj = DataModelConverter.FromJson("""{"a":1}""");

		Assert.AreSame(obj.AsList(), Lazy(obj).AsOptionalObject());
		Assert.AreSame(DataModelList.EmptyObjectMetaType, Lazy(DataModelValue.Null).AsOptionalObject());
		Assert.ThrowsExactly<InvalidCastException>(() => Lazy(5).AsOptionalObject());
	}

	[TestMethod]
	public void AsOptionalArray_Array_ReturnsList()
	{
		var value = DataModelConverter.FromJson("""[1,2]""");

		Assert.AreSame(value.AsList(), value.AsOptionalArray());
	}

	[TestMethod]
	public void AsOptionalArray_MissingOrNull_ReturnsEmptyArray()
	{
		Assert.AreSame(DataModelList.EmptyArrayMetaType, DataModelValue.Undefined.AsOptionalArray());
		Assert.AreSame(DataModelList.EmptyArrayMetaType, DataModelValue.Null.AsOptionalArray());
		Assert.AreSame(DataModelList.EmptyArrayMetaType, new DataModelValue((DataModelList?)null).AsOptionalArray());
	}

	[TestMethod]
	public void AsOptionalArray_EmptyResult_HasNoItems()
	{
		var array = DataModelValue.Undefined.AsOptionalArray();

		Assert.IsTrue(array.IsArrayMetaType);
		Assert.AreEqual(expected: 0, array.Count);
	}

	[TestMethod]
	[DataRow("""{}""")]
	[DataRow("""{"a":1}""")]
	[DataRow("""5""")]
	[DataRow("\"text\"")]
	[DataRow("""false""")]
	public void AsOptionalArray_OtherKind_Throws(string json)
	{
		var value = DataModelConverter.FromJson(json);

		Assert.ThrowsExactly<InvalidCastException>(() => value.AsOptionalArray());
	}

	[TestMethod]
	public void AsOptionalArray_ListWithoutMetaType_Throws()
	{
		DataModelValue value = new DataModelList { 1, 2 };

		Assert.ThrowsExactly<InvalidCastException>(() => value.AsOptionalArray());
	}

	[TestMethod]
	public void AsOptionalArray_LazyValue_IsResolved()
	{
		var array = DataModelConverter.FromJson("""[1]""");

		Assert.AreSame(array.AsList(), Lazy(array).AsOptionalArray());
		Assert.AreSame(DataModelList.EmptyArrayMetaType, Lazy(DataModelValue.Undefined).AsOptionalArray());
		Assert.ThrowsExactly<InvalidCastException>(() => Lazy("x").AsOptionalArray());
	}
}
