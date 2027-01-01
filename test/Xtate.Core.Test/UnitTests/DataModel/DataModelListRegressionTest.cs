// Copyright © 2019-2027 Sergii Artemenko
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

using System.Threading;
using Xtate.DataTypes;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataModelListRegressionTest
{
	[TestMethod]
	public void SetMetadataBeyondCountDoesNotTouchOtherEntries()
	{
		var list = new DataModelList { { "a", 1 }, { "b", 2 } };
		var metadata = new DataModelList();

		list.SetMetadata(index: 4, metadata);

		Assert.AreEqual(expected: 5, list.Count);
		Assert.AreEqual(expected: 1, (int)list["a"]);
		Assert.IsNull(list.GetMetadata(0));
		Assert.AreSame(metadata, list.GetMetadata(4));
	}

	[TestMethod]
	public void EntriesBeyondStorageReportTheirIndex()
	{
		var list = new DataModelList { 1, 2, 3, 4 };
		list.SetLength(6);

		CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5 }, list.Entries.Select(entry => entry.Index).ToArray());
		Assert.AreEqual(expected: 4, list.IndexOf(DataModelValue.Undefined));
		Assert.IsTrue(list.TryGet(index: 5, out var entry));
		Assert.AreEqual(expected: 5, entry.Index);
	}

	[TestMethod]
	public void SettingByIndexKeepsKeyAndMetadata()
	{
		var metadata = new DataModelList { "m" };
		var list = new DataModelList { { "a", 1 } };
		list.SetMetadata(index: 0, metadata);

		list[0] = 5;

		Assert.AreEqual(expected: 5, (int)list["a"]);
		Assert.AreSame(metadata, list.GetMetadata(0));

		list[2] = 7;

		Assert.AreEqual(expected: 7, (int)list[2]);
		Assert.IsFalse(list.TryGet(index: 2, out var entry) && entry.Key is not null);
	}

	[TestMethod]
	public void CaseInsensitiveLookupReportsStoredKey()
	{
		var list = new DataModelList { { "name", 1 } };

		Assert.IsTrue(list.TryGet(key: "NAME", caseInsensitive: true, out var entry));
		Assert.AreEqual(expected: "name", entry.Key);
		Assert.AreEqual(expected: "name", list.ListEntries(key: "NAME", caseInsensitive: true).Single().Key);

		var caseInsensitiveList = new DataModelList(caseInsensitive: true) { { "name", 1 } };
		caseInsensitiveList.SetMetadata(key: "NAME", new DataModelList());

		Assert.AreEqual(expected: "name", caseInsensitiveList.Keys.Single());
	}

	[TestMethod]
	public void RemoveAllHandlesManyMatchesOnNormalStack()
	{
		const int count = 100_000;
		var result = false;
		var remaining = -1;

		var thread = new Thread(
			() =>
			{
				var list = new DataModelList { { "keep", 0 } };

				for (var i = 0; i < count; i++)
				{
					list.Add(key: "x", i);
				}

				result = list.RemoveAll("x");
				remaining = list.Count;
			}, 1024 * 1024);

		thread.Start();
		thread.Join();

		Assert.IsTrue(result);
		Assert.AreEqual(expected: 1, remaining);
	}

	[TestMethod]
	public void RemoveAllRespectsCaseSensitivity()
	{
		var list = new DataModelList { { "a", 1 }, { "A", 2 }, { "b", 3 }, { "a", 4 } };

		Assert.IsTrue(list.RemoveAll(key: "a", caseInsensitive: false));
		CollectionAssert.AreEqual(new[] { "A", "b" }, list.Keys.ToArray());

		Assert.IsTrue(list.RemoveAll(key: "a", caseInsensitive: true));
		CollectionAssert.AreEqual(new[] { "b" }, list.Keys.ToArray());

		Assert.IsFalse(list.RemoveAll("z"));
	}

	[TestMethod]
	public void ToStringAndTryFormatAgree()
	{
		var buffer = new char[64];

		foreach (var list in new[] { new DataModelList { { "a", 1 } }, new DataModelList(), new DataModelList { 1, 2 } })
		{
			Assert.IsTrue(list.TryFormat(buffer, out var written, format: default, formatProvider: null));
			Assert.AreEqual(list.ToString(), new string(buffer, startIndex: 0, written));
			Assert.AreEqual(list.ToString(), $"{list}");
		}
	}

	[TestMethod]
	public void RemoveBeyondCountRaisesNoChange()
	{
		var list = new DataModelList { 1 };
		var changes = 0;
		list.Change += (_, in _) => changes++;

		Assert.IsFalse(list.Remove(5));
		Assert.AreEqual(expected: 0, changes);
	}

	[TestMethod]
	public void InvalidIndexesAreRejectedUpFront()
	{
		var list = new DataModelList { 1 };

		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => list.Insert(index: -1, item: 2));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => list.Set(int.MaxValue, key: null, value: 2, metadata: null));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => list.Insert(int.MaxValue, key: null, value: 2, metadata: null));
		Assert.IsFalse(list.CanSet(int.MaxValue));
		Assert.AreEqual(expected: 1, list.Count);
	}

	[TestMethod]
	public void BooleanFormatsInLowerCase()
	{
		var buffer = new char[8];

		Assert.AreEqual(expected: "true", new DataModelValue(true).ToString());
		Assert.AreEqual(expected: "false", new DataModelValue(false).ToString());
		Assert.IsTrue(new DataModelValue(false).TryFormat(buffer, out var written, format: default, formatProvider: null));
		Assert.AreEqual(expected: "false", new string(buffer, startIndex: 0, written));
	}

	[TestMethod]
	public void ToStringOfAListThatContainsItselfEnds()
	{
		var array = new DataModelList { 1 };
		array.Add(array);
		var obj = new DataModelList { { "a", 1 } };
		obj.Add(key: "child", new DataModelList { { "parent", obj } });

		Assert.AreEqual(expected: "[1,[...]]", array.ToString());
		Assert.AreEqual(expected: "{a=1,child={parent={...}}}", obj.ToString());
		Assert.AreEqual(expected: "{a=1,child={parent={...}}}", $"{obj}");
	}

	[TestMethod]
	public void ToStringWritesAListUsedTwiceBothTimes()
	{
		var shared = new DataModelList { 1 };

		Assert.AreEqual(expected: "[[1],[1]]", new DataModelList { shared, shared }.ToString());
	}

	/// <summary>Each list is a short step from the root, but the last one leads through all the others.</summary>
	[TestMethod]
	public void ToStringOfAVeryDeepListEnds()
	{
		var list = new DataModelList { 1 };

		for (var level = 0; level < 100_000; level++)
		{
			list = new DataModelList { list };
		}

		Assert.AreEqual(new string(c: '[', count: 64) + "[...]" + new string(c: ']', count: 64), list.ToString());
	}
}
