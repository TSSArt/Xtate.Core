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

using System.Collections;
using System.Collections.ObjectModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataModelValueUsabilityTest
{
	[TestMethod]
	public void TypeMismatchThrowsInvalidCastWithActualType()
	{
		var exception = Assert.ThrowsExactly<InvalidCastException>(() => new DataModelValue(5).AsString());
		StringAssert.Contains(exception.Message, nameof(DataModelValueType.Number));

		exception = Assert.ThrowsExactly<InvalidCastException>(() => _ = (int)new DataModelValue("x"));
		StringAssert.Contains(exception.Message, nameof(DataModelValueType.String));

		exception = Assert.ThrowsExactly<InvalidCastException>(() => DataModelValue.Undefined.AsList());
		StringAssert.Contains(exception.Message, nameof(DataModelValueType.Undefined));
	}

	[TestMethod]
	public void UnsignedNumbersConvertImplicitly()
	{
		DataModelValue b = (byte)200;
		DataModelValue us = (ushort)60000;
		DataModelValue ui = uint.MaxValue;
		DataModelValue small = 5UL;
		DataModelValue big = ulong.MaxValue;
		DataModelValue nullable = (ulong?)null;

		Assert.AreEqual(DataModelNumberType.Int32, b.AsNumber().Type);
		Assert.AreEqual(expected: 200, (int)b);
		Assert.AreEqual(expected: 60000, (int)us);
		Assert.AreEqual(DataModelNumberType.Int64, ui.AsNumber().Type);
		Assert.AreEqual(uint.MaxValue, (long)ui);
		Assert.AreEqual(DataModelNumberType.Int64, small.AsNumber().Type);
		Assert.AreEqual(DataModelNumberType.Decimal, big.AsNumber().Type);
		Assert.AreEqual(ulong.MaxValue, (decimal)big);
		Assert.AreEqual(DataModelValueType.Null, nullable.Type);

		Assert.AreEqual(DataModelValue.FromUInt64(5UL), DataModelValue.FromObject(5UL));
		Assert.AreEqual(DataModelValue.FromByte((byte?)7), DataModelValue.FromUInt16((ushort?)7));
		Assert.AreEqual(DataModelValue.Null, DataModelValue.FromUInt32(null));
	}

	[TestMethod]
	public void DecimalExplicitConversions()
	{
		DataModelValue value = 1.25m;

		Assert.AreEqual(expected: 1.25m, (decimal)value);
		Assert.AreEqual(expected: 1.25m, (decimal?)value);
		Assert.IsFalse(((decimal?)DataModelValue.Null).HasValue);
	}

	[TestMethod]
	public void SingleAndUnsignedExplicitConversions()
	{
		Assert.AreEqual(expected: 1.5f, (float)new DataModelValue(1.5));
		Assert.AreEqual(expected: 2.25f, (float?)new DataModelValue(2.25m));
		Assert.IsFalse(((float?)DataModelValue.Null).HasValue);

		Assert.AreEqual(uint.MaxValue, (uint)DataModelValue.FromUInt32(uint.MaxValue));
		Assert.AreEqual(expected: 7u, (uint?)new DataModelValue(7));
		Assert.IsFalse(((uint?)DataModelValue.Null).HasValue);
		Assert.ThrowsExactly<OverflowException>(() => _ = (uint)new DataModelValue(-1));

		Assert.AreEqual(ulong.MaxValue, (ulong)DataModelValue.FromUInt64(ulong.MaxValue));
		Assert.AreEqual(expected: 5UL, (ulong)DataModelValue.FromUInt64(5UL));
		Assert.AreEqual(expected: 3UL, (ulong?)new DataModelValue(3.0));
		Assert.IsFalse(((ulong?)DataModelValue.Null).HasValue);
		Assert.ThrowsExactly<OverflowException>(() => _ = (ulong)new DataModelValue(-1L));
	}

	[TestMethod]
	public void SmallIntegerExplicitConversions()
	{
		DataModelValue value = (byte)200;

		Assert.AreEqual((byte)200, (byte)value);
		Assert.AreEqual((byte?)200, (byte?)value);
		Assert.AreEqual((ushort)60000, (ushort)DataModelValue.FromUInt16(60000));
		Assert.AreEqual((ushort?)7, (ushort?)new DataModelValue(7));
		Assert.AreEqual((short)-5, (short)new DataModelValue(-5));
		Assert.AreEqual((short?)-5, (short?)new DataModelValue(-5));
		Assert.AreEqual((sbyte)-5, (sbyte)new DataModelValue(-5.0));
		Assert.AreEqual((sbyte?)-5, (sbyte?)new DataModelValue(-5m));

		Assert.IsFalse(((byte?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((ushort?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((short?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((sbyte?)DataModelValue.Null).HasValue);

		Assert.ThrowsExactly<OverflowException>(() => _ = (byte)new DataModelValue(256));
		Assert.ThrowsExactly<OverflowException>(() => _ = (ushort)new DataModelValue(-1));
		Assert.ThrowsExactly<OverflowException>(() => _ = (short)new DataModelValue(40000));
		Assert.ThrowsExactly<OverflowException>(() => _ = (sbyte)new DataModelValue(128));
	}

	[TestMethod]
	public void FromObjectReadsKeyValuePairsOfAnyType()
	{
		var value = DataModelValue.FromObject(
			new List<object> { new KeyValuePair<string, int>(key: "a", value: 1), new KeyValuePair<long, string>(key: 2, value: "b"), 3, new KeyValuePair<string, int>(key: "c", value: 4) });

		Assert.AreEqual(expected: 4, value.AsList().Count);
		Assert.AreEqual(expected: 1, (int)value["a"]);
		Assert.AreEqual(expected: "b", value["2"].AsString());
		Assert.AreEqual(expected: 3, (int)value[2]);
		Assert.AreEqual(expected: 4, (int)value["c"]);

		var concurrent = DataModelValue.FromObject(new ConcurrentDictionary<string, string> { ["k"] = "v" });

		Assert.AreEqual(expected: "v", concurrent["k"].AsString());
	}

	[TestMethod]
	public void FromObjectSupportsGenericAndNonGenericDictionaries()
	{
		var typed = DataModelValue.FromObject(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
		Assert.AreEqual(expected: 1, (int)typed["a"]);
		Assert.AreEqual(expected: 2, (int)typed["b"]);

		var readOnly = DataModelValue.FromObject(new ReadOnlyOnlyDictionary(new Dictionary<string, object?> { ["x"] = "y" }));
		Assert.AreEqual(expected: "y", readOnly["x"].AsString());

		var nested = DataModelValue.FromObject(new Dictionary<string, DataModelValue> { ["v"] = new DataModelList { 1, 2 } });
		Assert.AreEqual(expected: 2, (int)nested["v"][1]);

		var hashtable = DataModelValue.FromObject(new Hashtable { ["k"] = true });
		Assert.IsTrue((bool)hashtable["k"]);

		var pairs = DataModelValue.FromObject(new List<KeyValuePair<string, string>> { new(key: "k", value: "v"), new(key: "k", value: "w") });
		Assert.AreEqual(expected: 2, pairs.AsList().Count);
		Assert.AreEqual(expected: "v", pairs["k"].AsString());

		var nonStringKeys = DataModelValue.FromObject(new Hashtable { [1] = 1, [2.5m] = "x" });
		Assert.AreEqual(expected: 2, nonStringKeys.AsList().Count);
		Assert.AreEqual(expected: 1, (int)nonStringKeys["1"]);
		Assert.AreEqual(expected: "x", nonStringKeys["2.5"].AsString());
	}

	[TestMethod]
	public void FromObjectDoesNotShareListsBetweenEqualAnonymousObjects()
	{
		var value = DataModelValue.FromObject(new[] { new { a = 1 }, new { a = 1 } });

		Assert.AreNotSame(value[0].AsList(), value[1].AsList());

		value[0].AsList()["a"] = 2;

		Assert.AreEqual(expected: 1, (int)value[1]["a"]);
	}

	[TestMethod]
	public void FromObjectPreservesSharedReferences()
	{
		var shared = new { a = 1 };
		var value = DataModelValue.FromObject(new[] { shared, shared });

		Assert.AreSame(value[0].AsList(), value[1].AsList());
	}

	[TestMethod]
	public void StructuralComparerComparesContent()
	{
		var comparer = DataModelValue.StructuralComparer;

		DataModelValue left = new DataModelList { { "a", 1 }, { "b", new DataModelList { "x", 2.0 } } };
		DataModelValue right = new DataModelList { { "a", 1.0 }, { "b", new DataModelList { "x", 2 } } };
		DataModelValue different = new DataModelList { { "a", 1 }, { "b", new DataModelList { "x", 3 } } };
		DataModelValue reordered = new DataModelList { { "b", new DataModelList { "x", 2 } }, { "a", 1 } };

		Assert.AreNotEqual(left, right);
		Assert.IsTrue(comparer.Equals(left, right));
		Assert.AreEqual(comparer.GetHashCode(left), comparer.GetHashCode(right));
		Assert.IsFalse(comparer.Equals(left, different));
		Assert.IsFalse(comparer.Equals(left, reordered));
		Assert.IsFalse(comparer.Equals(left, DataModelValue.Null));
		Assert.IsFalse(comparer.Equals(DataModelValue.Undefined, DataModelValue.Null));
		Assert.IsTrue(comparer.Equals(x: "s", y: "s"));
	}

	[TestMethod]
	public void StructuralComparerHandlesCycles()
	{
		var left = new DataModelList { 1 };
		left.Add(left);
		var right = new DataModelList { 1 };
		right.Add(right);

		Assert.IsTrue(DataModelValue.StructuralComparer.Equals(left, right));
		Assert.AreEqual(DataModelValue.StructuralComparer.GetHashCode(left), DataModelValue.StructuralComparer.GetHashCode(right));
	}

	[TestMethod]
	public void StructuralWithMetadataComparerChecksMetadata()
	{
		var parsed = DataModelConverter.FromJson("""{"a":[1,2]}""");
		DataModelValue built = new DataModelList { { "a", new DataModelList { 1, 2 } } };

		Assert.IsTrue(DataModelValue.StructuralComparer.Equals(parsed, built));
		Assert.IsFalse(DataModelValue.StructuralWithMetadataComparer.Equals(parsed, built));
		Assert.IsTrue(DataModelValue.StructuralWithMetadataComparer.Equals(parsed, DataModelConverter.FromJson("""{"a":[1,2]}""")));

		var xml1 = DataModelConverter.FromXml("""<a x="1"><b/></a>""");
		var xml2 = DataModelConverter.FromXml("""<a x="2"><b/></a>""");

		Assert.IsTrue(DataModelValue.StructuralComparer.Equals(xml1, xml2));
		Assert.IsFalse(DataModelValue.StructuralWithMetadataComparer.Equals(xml1, xml2));
	}

	private sealed class ReadOnlyOnlyDictionary(IDictionary<string, object?> inner) : IReadOnlyDictionary<string, object?>
	{
		private readonly ReadOnlyDictionary<string, object?> _inner = new(inner);

	#region Interface IEnumerable

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	#endregion

	#region Interface IEnumerable<KeyValuePair<string,object?>>

		public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _inner.GetEnumerator();

	#endregion

	#region Interface IReadOnlyCollection<KeyValuePair<string,object?>>

		public int Count => _inner.Count;

	#endregion

	#region Interface IReadOnlyDictionary<string,object?>

		public object? this[string key] => _inner[key];

		public bool ContainsKey(string key) => _inner.ContainsKey(key);

		public bool TryGetValue(string key, out object? value) => _inner.TryGetValue(key, out value);

		public IEnumerable<string> Keys => _inner.Keys;

		public IEnumerable<object?> Values => _inner.Values;

	#endregion
	}
}
