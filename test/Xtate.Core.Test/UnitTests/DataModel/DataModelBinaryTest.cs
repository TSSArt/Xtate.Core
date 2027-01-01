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

using System.Globalization;
using System.IO;
using Xtate.DataModel.Services;
using Xtate.DataTypes;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataModelBinaryTest
{
	private static DataModelValue RoundTrip(DataModelValue value) => DataModelConverter.FromBinary(DataModelConverter.ToBinary(value));

	private static byte[] Bytes(string hex) => [.. hex.Split(separator: ' ').Select(item => byte.Parse(item, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];

	[TestMethod]
	public void FormatIsFixed()
	{
		var list = new DataModelList(caseInsensitive: true) { { "k", 258 }, { "s", "é" } };
		list.Add(true);
		list.Add(list);

		Assert.AreEqual(expected: "01-0A-01-04-01-01-6B-05-02-01-00-00-01-01-73-04-02-C3-A9-00-03-00-0B-00", BitConverter.ToString(DataModelConverter.ToBinary(list)));
	}

	[TestMethod]
	public void SimpleValuesKeepTheirType()
	{
		Assert.AreEqual(DataModelValueType.Undefined, RoundTrip(DataModelValue.Undefined).Type);
		Assert.AreEqual(DataModelValueType.Null, RoundTrip(DataModelValue.Null).Type);
		Assert.IsTrue(RoundTrip(true).AsBoolean());
		Assert.IsFalse(RoundTrip(false).AsBoolean());
		Assert.AreEqual(expected: "", RoundTrip("").AsString());
		Assert.AreEqual(expected: "2026-01-02", RoundTrip("2026-01-02").AsString());
		Assert.AreEqual(expected: "Привет 😀\0", RoundTrip("Привет 😀\0").AsString());
	}

	[TestMethod]
	public void LongStringIsKept()
	{
		var text = new string(c: 'я', count: 100_000);

		Assert.AreEqual(text, RoundTrip(text).AsString());
	}

	[TestMethod]
	public void HalfOfASurrogatePairIsReplaced()
	{
		Assert.AreEqual(expected: "a\uFFFDb", RoundTrip("a\uD83Db").AsString());
	}

	[TestMethod]
	public void NumbersKeepTypeAndPrecision()
	{
		AssertNumber(int.MinValue, DataModelNumberType.Int32);
		AssertNumber(int.MaxValue, DataModelNumberType.Int32);
		AssertNumber(DataModelNumber.FromInt64(1), DataModelNumberType.Int64);
		AssertNumber(value: 9007199254740993L, DataModelNumberType.Int64);
		AssertNumber(long.MinValue, DataModelNumberType.Int64);
		AssertNumber(value: 0.1, DataModelNumberType.Double);
		AssertNumber(double.NegativeInfinity, DataModelNumberType.Double);
		AssertNumber(decimal.MinValue, DataModelNumberType.Decimal);

		Assert.IsTrue(RoundTrip(double.NaN).AsNumber().IsNaN());
		Assert.AreEqual(expected: "-1.2300", RoundTrip(-1.2300m).AsNumber().ToDecimal().ToString(CultureInfo.InvariantCulture));

		return;

		static void AssertNumber(DataModelNumber value, DataModelNumberType type)
		{
			var result = RoundTrip(value).AsNumber();

			Assert.AreEqual(type, result.Type);
			Assert.AreEqual(value, result);
		}
	}

	[TestMethod]
	public void DatesKeepKindAndOffset()
	{
		var utc = new DateTime(year: 2026, month: 12, day: 31, hour: 23, minute: 59, second: 58, DateTimeKind.Utc).AddTicks(7);
		var unspecified = new DateTime(year: 2026, month: 1, day: 2);
		var offset = new DateTimeOffset(year: 2026, month: 1, day: 2, hour: 3, minute: 4, second: 5, new TimeSpan(hours: -5, minutes: -30, seconds: 0));

		var utcResult = RoundTrip(utc).AsDateTime();
		Assert.AreEqual(DataModelDateTimeType.DateTime, utcResult.Type);
		Assert.AreEqual(utc, utcResult.ToDateTime());
		Assert.AreEqual(DateTimeKind.Utc, utcResult.ToDateTime().Kind);

		Assert.AreEqual(unspecified, RoundTrip(unspecified).AsDateTime().ToDateTime());
		Assert.AreEqual(DateTimeKind.Unspecified, RoundTrip(unspecified).AsDateTime().ToDateTime().Kind);

		var offsetResult = RoundTrip(offset).AsDateTime();
		Assert.AreEqual(DataModelDateTimeType.DateTimeOffset, offsetResult.Type);
		Assert.IsTrue(offset.EqualsExact(offsetResult.ToDateTimeOffset()));

		Assert.AreEqual(DateTime.MaxValue, RoundTrip(DateTime.MaxValue).AsDateTime().ToDateTime());
		Assert.AreEqual(DateTimeOffset.MinValue, RoundTrip(DateTimeOffset.MinValue).AsDateTime().ToDateTimeOffset());
	}

	[TestMethod]
	public void ListKeepsKeysDuplicatesAndUndefinedEntries()
	{
		var list = new DataModelList { { "a", 1 }, { "a", 2 } };
		list.Add("no key");
		list.Add(key: "", DataModelValue.Null);
		list.SetLength(6);

		var result = RoundTrip(list).AsList();

		CollectionAssert.AreEqual(new[] { "a", "a", null, "", null, null }, result.Entries.Select(entry => entry.Key).ToArray());
		Assert.AreEqual(expected: 6, result.Count);
		Assert.AreEqual(expected: 2, result[1].AsNumber().ToInt32());
		Assert.AreEqual(expected: "no key", result[2].AsString());
		Assert.AreEqual(DataModelValueType.Null, result[3].Type);
		Assert.AreEqual(DataModelValueType.Undefined, result[5].Type);
	}

	[TestMethod]
	public void ListKeepsCaseInsensitivity()
	{
		Assert.AreEqual(expected: 1, RoundTrip(new DataModelList(caseInsensitive: true) { { "Key", 1 } }).AsList()["KEY"].AsNumber().ToInt32());
		Assert.IsTrue(RoundTrip(new DataModelList { { "Key", 1 } }).AsList()["KEY"].IsUndefined);
	}

	[TestMethod]
	[DataRow("{}")]
	[DataRow("[]")]
	[DataRow("{\"object\":{},\"array\":[[],{}]}")]
	public void JsonShapeIsKept(string json)
	{
		Assert.AreEqual(json, DataModelConverter.ToJson(RoundTrip(DataModelConverter.FromJson(json))));
	}

	[TestMethod]
	public void XmlMetadataIsKept()
	{
		var value = DataModelConverter.FromXml("""<a xmlns="urn:a" x="1"><b/>text</a>""");

		Assert.IsTrue(DataModelValue.StructuralWithMetadataComparer.Equals(value, RoundTrip(value)));
	}

	[TestMethod]
	public void SharedListStaysOneList()
	{
		var shared = new DataModelList { 1 };

		var result = RoundTrip(new DataModelList { shared, shared }).AsList();

		Assert.AreSame(result[0].AsList(), result[1].AsList());
	}

	[TestMethod]
	public void ListSharedByEntryAndItsMetadataStaysOneList()
	{
		var shared = new DataModelList { 1 };
		var list = new DataModelList();
		list.Add(key: "k", shared, shared);
		list.SetMetadata(shared);

		var result = RoundTrip(list).AsList();

		Assert.AreEqual(expected: 1, result["k"].AsList()[0].AsNumber().ToInt32());
		Assert.AreSame(result["k"].AsList(), result.GetMetadata("k"));
		Assert.AreSame(result["k"].AsList(), result.GetMetadata());
	}

	[TestMethod]
	public void CyclesAreKept()
	{
		var list = new DataModelList();
		var child = new DataModelList { { "parent", list } };
		list.Add(key: "child", child);
		list.SetMetadata(new DataModelList { { "owner", list } });

		var result = RoundTrip(list).AsList();

		Assert.AreSame(result, result["child"].AsList()["parent"].AsList());
		Assert.AreSame(result, result.GetMetadata()!["owner"].AsList());
	}

	[TestMethod]
	public void ResultIsWritable()
	{
		var list = new DataModelList { { "k", new DataModelList { 1 } } };
		list.MakeDeepConstant();

		var result = RoundTrip(list).AsList();

		Assert.AreEqual(DataModelAccess.Writable, result.Access);
		Assert.AreEqual(DataModelAccess.Writable, result["k"].AsList().Access);
	}

	[TestMethod]
	public void LazyValueIsWrittenAsItsContent()
	{
		var lazy = LazyValue.Create(() => new DataModelList { { "k", 1 } });

		Assert.AreEqual(expected: 1, RoundTrip(lazy).AsList()["k"].AsNumber().ToInt32());
	}

	[TestMethod]
	public void NestingUpToTheLimitIsKept()
	{
		var result = RoundTrip(Nested(64));

		for (var level = 1; level < 64; level++)
		{
			result = result.AsList()[0];
		}

		Assert.AreEqual(expected: 0, result.AsList().Count);
	}

	[TestMethod]
	public void DeeperNestingIsNotWritten()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() => DataModelConverter.ToBinary(Nested(65)));
	}

	[TestMethod]
	public void DeeperNestingIsNotRead()
	{
		// Version, then 100 000 lists of one entry, which is the next list.
		var bytes = new byte[1 + 4 * 100_000];
		bytes[0] = 1;

		for (var index = 1; index < bytes.Length; index += 4)
		{
			bytes[index] = 0x0A;
			bytes[index + 2] = 1;
		}

		Assert.ThrowsExactly<InvalidDataException>(() => DataModelConverter.FromBinary(bytes));
	}

	private static DataModelList Nested(int levels)
	{
		var list = new DataModelList();

		for (var level = 1; level < levels; level++)
		{
			list = new DataModelList { list };
		}

		return list;
	}

	[TestMethod]
	public void EveryTruncatedDocumentIsRefused()
	{
		var bytes = DocumentWithEveryType();

		for (var length = 0; length < bytes.Length; length++)
		{
			var truncated = bytes.Take(length).ToArray();

			Assert.ThrowsExactly<InvalidDataException>(() => DataModelConverter.FromBinary(truncated), $"Length {length}");
		}
	}

	[TestMethod]
	public void DocumentWithAChangedByteIsReadOrRefused()
	{
		var original = DocumentWithEveryType();

		for (var index = 0; index < original.Length; index++)
		{
			for (var value = 0; value <= byte.MaxValue; value++)
			{
				var bytes = (byte[])original.Clone();
				bytes[index] = (byte)value;

				try
				{
					// What is read must be usable: it can be written again.
					DataModelConverter.ToBinary(DataModelConverter.FromBinary(bytes));
				}
				catch (InvalidDataException)
				{
					// Refused. Any other exception fails the test.
				}
			}
		}
	}

	private static byte[] DocumentWithEveryType()
	{
		var list = new DataModelList { { "text", "value" }, { "int", 1 }, { "long", 1L }, { "double", 0.5 }, { "decimal", 1m }, { "date", new DateTime(year: 2026, month: 1, day: 2) } };
		list.Add(key: "self", list, new DataModelList { "metadata" });

		return DataModelConverter.ToBinary(list);
	}

	[TestMethod]
	[DataRow("00 01", DisplayName = "Version before the first")]
	[DataRow("02 01", DisplayName = "Version after the last")]
	[DataRow("01 0C", DisplayName = "Unknown type")]
	[DataRow("01 04 01 FF", DisplayName = "String that is not UTF-8")]
	[DataRow("01 0A 00 01 01 01 FF 01", DisplayName = "Key that is not UTF-8")]
	[DataRow("01 0A 00 01 04 01", DisplayName = "Unknown entry flag")]
	[DataRow("01 01 01", DisplayName = "Bytes after the value")]
	[DataRow("01 04 FF FF FF FF 07", DisplayName = "String longer than the document")]
	[DataRow("01 04 FF FF FF FF 0F", DisplayName = "Length over the 32-bit range")]
	[DataRow("01 04 80 80 80 80 80 00", DisplayName = "Length without an end")]
	[DataRow("01 08 00 00 00 00 00 00 00 00 00 00 00 00 00 00 FF 00", DisplayName = "Decimal with a wrong scale")]
	[DataRow("01 09 FF FF FF FF FF FF FF 3F 00 00", DisplayName = "Ticks after the last date")]
	[DataRow("01 09 00 00 00 00 00 00 00 80 FF 7F", DisplayName = "Offset of more than 14 hours")]
	[DataRow("01 0A 04 00", DisplayName = "Unknown list flag")]
	[DataRow("01 0A 02 01 00", DisplayName = "Metadata that is not a list")]
	[DataRow("01 0A 00 FF FF FF FF 07", DisplayName = "More entries than the document holds")]
	[DataRow("01 0B 00", DisplayName = "Reference before any list")]
	[DataRow("01 0A 00 01 00 0B 01", DisplayName = "Reference to a list that has not begun")]
	public void MalformedDocumentIsRefused(string hex)
	{
		Assert.ThrowsExactly<InvalidDataException>(() => DataModelConverter.FromBinary(Bytes(hex)));
	}
}
