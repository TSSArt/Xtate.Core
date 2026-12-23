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

using Xtate.Persistence.Extensions;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     Values written through nested buckets are read through the same path of keys, and through no other path: keys
///     of numbers, strings and enumerations, deep nesting, and keys longer than the eight bytes a bucket keeps inline.
/// </summary>
[TestClass]
public class BucketNestedKeyRoundTripTest
{
	private const string Long = "a-key-that-is-much-longer-than-eight-bytes";

	[TestMethod]
	public void ValueUnderMixedKeysOfSixLevels_IsReadThroughTheSamePath()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);

		root.Nested(Part.States).Nested(3).Nested("name").Nested(Part.Data).Nested(70_000).Nested(Long).Add(key: 7, value: "deep");

		Assert.AreEqual(expected: "deep", root.Nested(Part.States).Nested(3).Nested("name").Nested(Part.Data).Nested(70_000).Nested(Long).GetString(7));
	}

	[TestMethod]
	public void ValueUnderMixedKeys_IsNotReadThroughAPathThatDiffersInOneKey()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);

		root.Nested(Part.States).Nested(3).Nested("name").Nested(Long).Add(key: 7, value: "deep");

		Assert.IsNull(root.Nested(Part.Data).Nested(3).Nested("name").Nested(Long).GetString(7));
		Assert.IsNull(root.Nested(Part.States).Nested(4).Nested("name").Nested(Long).GetString(7));
		Assert.IsNull(root.Nested(Part.States).Nested(3).Nested("nam").Nested(Long).GetString(7));
		Assert.IsNull(root.Nested(Part.States).Nested(3).Nested("name").Nested(Long + "!").GetString(7));
		Assert.IsNull(root.Nested(Part.States).Nested(3).Nested("name").Nested(Long).GetString(8));
		Assert.IsNull(root.Nested(Part.States).Nested(3).Nested("name").GetString(7));
		Assert.AreEqual(expected: "deep", root.Nested(Part.States).Nested(3).Nested("name").Nested(Long).GetString(7));
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(3)]
	[DataRow(4)]
	[DataRow(5)]
	[DataRow(6)]
	[DataRow(7)]
	[DataRow(8)]
	[DataRow(9)]
	[DataRow(16)]
	[DataRow(17)]
	[DataRow(40)]
	public void ValuesUnderNestedStringKeysOfEveryLength_AreReadEachThroughItsOwnPath(int length)
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		var first = new string(c: 'a', length);
		var second = new string(c: 'a', length - 1) + "b";

		root.Nested(first).Nested(first).Add(first, value: "first");
		root.Nested(first).Nested(second).Add(first, value: "second");
		root.Nested(second).Nested(first).Add(second, value: "third");

		Assert.AreEqual(expected: "first", root.Nested(first).Nested(first).GetString(first));
		Assert.AreEqual(expected: "second", root.Nested(first).Nested(second).GetString(first));
		Assert.AreEqual(expected: "third", root.Nested(second).Nested(first).GetString(second));
		Assert.IsNull(root.Nested(second).Nested(second).GetString(first));
		Assert.IsNull(root.Nested(first).Nested(first).GetString(second));
	}

	[TestMethod]
	public void ValuesUnderNumbersOfEverySize_AreReadEachThroughItsOwnPath()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		int[] numbers = [0, 1, 127, 128, 255, 256, 65_535, 65_536, 16_777_216, int.MaxValue, -1, int.MinValue];

		for (var i = 0; i < numbers.Length; i++)
		{
			root.Nested(numbers[i]).Nested(numbers[i]).Nested(numbers[i]).Add(numbers[i], i + 100);
		}

		Assert.AreEqual(expected: 100, root.Nested(0).Nested(0).Nested(0).GetInt32(0));
		Assert.AreEqual(expected: 101, root.Nested(1).Nested(1).Nested(1).GetInt32(1));
		Assert.AreEqual(expected: 102, root.Nested(127).Nested(127).Nested(127).GetInt32(127));
		Assert.AreEqual(expected: 103, root.Nested(128).Nested(128).Nested(128).GetInt32(128));
		Assert.AreEqual(expected: 104, root.Nested(255).Nested(255).Nested(255).GetInt32(255));
		Assert.AreEqual(expected: 105, root.Nested(256).Nested(256).Nested(256).GetInt32(256));
		Assert.AreEqual(expected: 106, root.Nested(65_535).Nested(65_535).Nested(65_535).GetInt32(65_535));
		Assert.AreEqual(expected: 107, root.Nested(65_536).Nested(65_536).Nested(65_536).GetInt32(65_536));
		Assert.AreEqual(expected: 108, root.Nested(16_777_216).Nested(16_777_216).Nested(16_777_216).GetInt32(16_777_216));
		Assert.AreEqual(expected: 109, root.Nested(int.MaxValue).Nested(int.MaxValue).Nested(int.MaxValue).GetInt32(int.MaxValue));
		Assert.AreEqual(expected: 110, root.Nested(-1).Nested(-1).Nested(-1).GetInt32(-1));
		Assert.AreEqual(expected: 111, root.Nested(int.MinValue).Nested(int.MinValue).Nested(int.MinValue).GetInt32(int.MinValue));
	}

	[TestMethod]
	public void ValueUnderTwentyLevels_IsReadThroughTheSamePath()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var write = new Bucket(storage);
		var read = new Bucket(storage);
		var other = new Bucket(storage);

		for (var level = 0; level < 20; level++)
		{
			write = level % 2 == 0 ? write.Nested(level) : write.Nested("level-" + level);
			read = level % 2 == 0 ? read.Nested(level) : read.Nested("level-" + level);
			other = level % 2 == 0 ? other.Nested(level == 18 ? 1018 : level) : other.Nested("level-" + level);
		}

		write.Add(Part.Data, value: "bottom");

		Assert.AreEqual(expected: "bottom", read.GetString(Part.Data));
		Assert.IsNull(read.GetString(Part.States));
		Assert.IsNull(other.GetString(Part.Data));
	}

	[TestMethod]
	public void ValueUnderAKeyLongerThanTheStackBuffer_IsReadThroughTheSamePath()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		var huge = new string(c: 'k', count: 5_000);

		root.Nested(huge).Nested(1).Add(huge, value: "huge");

		Assert.AreEqual(expected: "huge", root.Nested(huge).Nested(1).GetString(huge));
		Assert.IsNull(root.Nested(huge).Nested(2).GetString(huge));
		Assert.IsNull(root.Nested(huge).Nested(1).GetString(new string(c: 'k', count: 4_999)));
	}

	[TestMethod]
	public void RemovalUnderNestedLongKeys_RemovesTheValueOrTheSubtreeAndNothingElse()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		var branch = root.Nested(Long).Nested(5).Nested(Part.States);

		branch.Add(key: "one", value: "1");
		branch.Add(key: "two", value: "2");
		branch.Nested(Long).Add(key: 1, value: "inner");
		root.Nested(Long).Nested(6).Add(key: "kept", value: "sibling");

		branch.Remove("one");

		Assert.IsNull(branch.GetString("one"));
		Assert.AreEqual(expected: "2", branch.GetString("two"));

		root.Nested(Long).Nested(5).RemoveSubtree(Part.States);

		Assert.IsNull(branch.GetString("two"));
		Assert.IsNull(branch.Nested(Long).GetString(1));
		Assert.AreEqual(expected: "sibling", root.Nested(Long).Nested(6).GetString("kept"));
	}

	private enum Part
	{
		States = 1,

		Data = 2
	}
}
