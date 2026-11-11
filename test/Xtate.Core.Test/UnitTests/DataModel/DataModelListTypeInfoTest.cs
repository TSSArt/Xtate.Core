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
public class DataModelListTypeInfoTest
{
	private const string TypeMetaKey = "__type";

	[TestMethod]
	public void SetTypeInfoAsObject_EmptyList_IsObject()
	{
		var list = new DataModelList();

		list.SetMetaTypeAsObject();

		Assert.IsTrue(list.IsObjectMetaType);
		Assert.IsFalse(list.IsArrayMetaType);
		Assert.AreEqual(expected: "{}", DataModelConverter.ToJson(list));
	}

	[TestMethod]
	public void SetTypeInfoAsArray_EmptyList_IsArray()
	{
		var list = new DataModelList();

		list.SetMetaTypeAsArray();

		Assert.IsTrue(list.IsArrayMetaType);
		Assert.IsFalse(list.IsObjectMetaType);
		Assert.AreEqual(expected: "[]", DataModelConverter.ToJson(list));
	}

	[TestMethod]
	public void SetTypeInfoAsArray_KeyedList_OverridesKeys()
	{
		var list = new DataModelList { { "a", 1 } };

		list.SetMetaTypeAsArray();

		Assert.IsTrue(list.IsArrayMetaType);
		Assert.IsFalse(list.IsObjectMetaType);
	}

	[TestMethod]
	public void SetTypeInfoAsObject_ListWithoutKeys_OverridesValues()
	{
		var list = new DataModelList { 1, 2 };

		list.SetMetaTypeAsObject();

		Assert.IsTrue(list.IsObjectMetaType);
		Assert.IsFalse(list.IsArrayMetaType);
	}

	[TestMethod]
	public void SetTypeInfo_Twice_ReplacesMark()
	{
		var list = new DataModelList();

		list.SetMetaTypeAsObject();
		list.SetMetaTypeAsArray();

		Assert.IsTrue(list.IsArrayMetaType);
		Assert.AreEqual(expected: 1, list.GetMetadata()!.Count);
		Assert.AreEqual(expected: "arr", list.GetMetadata()![TypeMetaKey].AsString());
	}

	[TestMethod]
	public void SetTypeInfo_KeepsOtherMetadataInPlace()
	{
		var metadata = new DataModelList { { "x", 1 } };
		var list = new DataModelList();
		list.SetMetadata(metadata);

		list.SetMetaTypeAsObject();

		Assert.AreSame(metadata, list.GetMetadata());
		Assert.AreEqual(expected: 1, metadata["x"].AsNumber().ToInt32());
		Assert.IsTrue(list.IsObjectMetaType);
	}

	[TestMethod]
	public void SetTypeInfo_ReplacesWritableMarkCreatedByConverter()
	{
		var list = new DataModelList();
		list.SetMetaTypeAsObject();

		list.SetMetaTypeAsArray();

		Assert.IsTrue(list.IsArrayMetaType);
		Assert.AreEqual(expected: 1, list.GetMetadata()!.Count);
	}

	[TestMethod]
	public void SetTypeInfo_MarkIsReadOnly()
	{
		var list = new DataModelList();
		list.SetMetaTypeAsObject();
		var metadata = list.GetMetadata()!;

		Assert.ThrowsExactly<InvalidOperationException>(() => metadata[TypeMetaKey] = "arr");
		Assert.ThrowsExactly<InvalidOperationException>(() => metadata.Remove(0));
		Assert.ThrowsExactly<InvalidOperationException>(() => metadata.Clear());
		Assert.IsTrue(list.IsObjectMetaType);
	}

	[TestMethod]
	public void SetTypeInfo_ConstantMetadata_IsReplacedByWritableCopy()
	{
		var metadata = new DataModelList { { "x", 1 } }.AsConstant();
		var list = new DataModelList();
		list.SetMetadata(metadata);

		list.SetMetaTypeAsArray();

		Assert.AreNotSame(metadata, list.GetMetadata());
		Assert.IsFalse(metadata.ContainsKey(TypeMetaKey, caseInsensitive: false));
		Assert.AreEqual(expected: 1, list.GetMetadata()!["x"].AsNumber().ToInt32());
		Assert.IsTrue(list.IsArrayMetaType);
	}

	[TestMethod]
	public void SetTypeInfo_RaisesSetMetadataChange()
	{
		var list = new DataModelList();
		var actions = new List<DataModelList.ChangeAction>();
		list.Change += (action, in _) => actions.Add(action);

		list.SetMetaTypeAsObject();
		list.ClearMetaType();

		CollectionAssert.AreEqual(new[] { DataModelList.ChangeAction.SetMetadata, DataModelList.ChangeAction.SetMetadata }, actions);
	}

	[TestMethod]
	public void ClearTypeInfo_OnlyMark_RemovesMetadata()
	{
		var list = new DataModelList();
		list.SetMetaTypeAsArray();

		list.ClearMetaType();

		Assert.IsNull(list.GetMetadata());
		Assert.IsFalse(list.IsArrayMetaType);
		Assert.IsFalse(list.IsObjectMetaType);
	}

	[TestMethod]
	public void ClearTypeInfo_RestoresShapeFromContent()
	{
		var list = new DataModelList { { "a", 1 } };
		list.SetMetaTypeAsArray();

		list.ClearMetaType();

		Assert.IsFalse(list.IsObjectMetaType);
		Assert.IsFalse(list.IsArrayMetaType);
		Assert.AreEqual(expected: "{\"a\":1}", DataModelConverter.ToJson(list));
	}

	[TestMethod]
	public void ClearTypeInfo_KeepsOtherMetadata()
	{
		var metadata = new DataModelList { { "x", 1 } };
		var list = new DataModelList();
		list.SetMetadata(metadata);
		list.SetMetaTypeAsObject();

		list.ClearMetaType();

		Assert.AreSame(metadata, list.GetMetadata());
		Assert.AreEqual(expected: 1, metadata.Count);
		Assert.IsFalse(metadata.ContainsKey(TypeMetaKey, caseInsensitive: false));
	}

	[TestMethod]
	public void ClearTypeInfo_WithoutMark_KeepsMetadata()
	{
		var metadata = new DataModelList { { "x", 1 } };
		var list = new DataModelList();
		list.SetMetadata(metadata);

		list.ClearMetaType();

		Assert.AreSame(metadata, list.GetMetadata());
		Assert.AreEqual(expected: 1, metadata.Count);
	}

	[TestMethod]
	public void ClearTypeInfo_WithoutMetadata_DoesNothing()
	{
		var list = new DataModelList();

		list.ClearMetaType();

		Assert.IsNull(list.GetMetadata());
	}

	[TestMethod]
	public void ClearTypeInfo_ConstantMetadata_IsReplacedByWritableCopy()
	{
		var metadata = new DataModelList { { "x", 1 }, { TypeMetaKey, "obj" } }.AsConstant();
		var list = new DataModelList();
		list.SetMetadata(metadata);

		list.ClearMetaType();

		Assert.AreNotSame(metadata, list.GetMetadata());
		Assert.IsTrue(metadata.ContainsKey(TypeMetaKey, caseInsensitive: false));
		Assert.IsFalse(list.GetMetadata()!.ContainsKey(TypeMetaKey, caseInsensitive: false));
		Assert.AreEqual(expected: 1, list.GetMetadata()!["x"].AsNumber().ToInt32());
	}

	[TestMethod]
	public void TypeInfo_ReadOnlyList_Throws()
	{
		var list = new DataModelList();
		list.MakeReadOnly();

		Assert.ThrowsExactly<InvalidOperationException>(list.SetMetaTypeAsObject);
		Assert.ThrowsExactly<InvalidOperationException>(list.SetMetaTypeAsArray);
		Assert.ThrowsExactly<InvalidOperationException>(list.ClearMetaType);
		Assert.IsNull(list.GetMetadata());
	}

	[TestMethod]
	public void TypeInfo_ConstantList_ThrowsAndKeepsMark()
	{
		var list = new DataModelList();
		list.SetMetaTypeAsObject();
		list.MakeDeepConstant();

		Assert.ThrowsExactly<InvalidOperationException>(list.SetMetaTypeAsArray);
		Assert.ThrowsExactly<InvalidOperationException>(list.ClearMetaType);
		Assert.IsTrue(list.IsObjectMetaType);
	}

	[TestMethod]
	public void TypeInfo_IsKeptByClone()
	{
		var list = new DataModelList();
		list.SetMetaTypeAsArray();

		var clone = list.CloneAsWritable();

		Assert.IsTrue(clone.IsArrayMetaType);
		Assert.ThrowsExactly<InvalidOperationException>(() => clone.GetMetadata()![TypeMetaKey] = "obj");

		clone.ClearMetaType();

		Assert.IsNull(clone.GetMetadata());
		Assert.IsTrue(list.IsArrayMetaType);
	}

	[TestMethod]
	public void TypeInfo_EmptyList_IsKeptByConstantClone()
	{
		var list = new DataModelList();
		list.SetMetaTypeAsObject();

		var constant = list.AsConstant();

		Assert.AreNotSame(DataModelList.Empty, constant);
		Assert.AreEqual(DataModelAccess.Constant, constant.Access);
		Assert.IsTrue(constant.IsObjectMetaType);
		Assert.AreSame(DataModelList.Empty, new DataModelList().AsConstant());
	}
}
