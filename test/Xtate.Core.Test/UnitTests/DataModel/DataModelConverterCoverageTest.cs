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

// ReSharper disable MethodHasAsyncOverload

using System.IO;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using Xtate.DataModel.Services;
using Xtate.DataModel.XPath.Internal;
using Xtate.DataTypes;
using Xtate.ResourceLoaders;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataModelConverterCoverageTest
{
	[TestMethod]
	[DataRow("{}")]
	[DataRow("[]")]
	[DataRow("{\"object\":{},\"array\":[]}")]
	[DataRow("[{},[]]")]
	public void JsonRoundTripPreservesEmptyContainerShape(string json)
	{
		Assert.AreEqual(json, DataModelConverter.ToJson(DataModelConverter.FromJson(json)));
	}

	[TestMethod]
	[DataRow(true, DisplayName = "Directly, as the first item")]
	[DataRow(false, DisplayName = "Through another list, after an item")]
	public async Task ListThatContainsItselfIsNoXml(bool directly)
	{
		var list = new DataModelList();

		if (directly)
		{
			list.Add(key: "self", list);
		}
		else
		{
			list.Add(key: "a", value: 1);
			list.Add(key: "child", new DataModelList { { "b", 2 }, { "parent", list } });
		}

		Assert.ThrowsExactly<InvalidOperationException>(() => DataModelConverter.ToXml(list));
		Assert.ThrowsExactly<InvalidOperationException>(() => DataModelConverter.ToXmlUtf8Bytes(list));
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await DataModelConverter.ToXmlAsync(new MemoryStream(), list));
	}

	[TestMethod]
	public void ListUsedTwiceIsWrittenAsXmlBothTimes()
	{
		var shared = new DataModelList { { "a", "1" } };

		Assert.AreEqual(expected: "<x><a>1</a></x><y><a>1</a></y>", DataModelConverter.ToXml(new DataModelList { { "x", shared }, { "y", shared } }));
	}

	[TestMethod]
	public void ListThatContainsItselfIsNoJson()
	{
		var array = new DataModelList { 1 };
		array.Add(array);

		Assert.ThrowsExactly<JsonException>(() => DataModelConverter.ToJson(array));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("unrecognized-extension-type")]
	public void UnrecognizedMetadataTypeFallsBackToTheActualListShape(string? type)
	{
		var array = new DataModelList { "value" };
		var obj = new DataModelList { ["key"] = "value" };
		array.SetMetadata(new DataModelList { ["type"] = type });
		obj.SetMetadata(new DataModelList { ["type"] = type });
		Assert.IsFalse(array.IsArrayMetaType);
		Assert.IsFalse(obj.IsObjectMetaType);
		Assert.AreEqual(expected: "[\"value\"]", DataModelConverter.ToJson(array));
		Assert.AreEqual(expected: "{\"key\":\"value\"}", DataModelConverter.ToJson(obj));
	}

	[TestMethod]
	public void ArrayAndObjectDetectionHonorsMetadataBeforeShapeHeuristics()
	{
		var empty = new DataModelList();
		var array = new DataModelList { "value" };
		var obj = new DataModelList { ["key"] = "value" };
		var forcedArray = new DataModelList();
		forcedArray.SetMetaTypeAsArray();
		forcedArray.Add(key: "key", value: "value");
		var forcedObject = new DataModelList();
		forcedObject.SetMetaTypeAsObject();
		forcedObject.Add("value");

		Assert.IsFalse(empty.IsArrayMetaType);
		Assert.IsFalse(empty.IsObjectMetaType);
		Assert.IsFalse(array.IsArrayMetaType);
		Assert.IsFalse(obj.IsObjectMetaType);
		Assert.IsTrue(forcedArray.IsArrayMetaType);
		Assert.IsFalse(forcedArray.IsObjectMetaType);
		Assert.IsFalse(forcedObject.IsArrayMetaType);
		Assert.IsTrue(forcedObject.IsObjectMetaType);
		Assert.AreEqual(expected: "{}", DataModelConverter.ToJson(empty));
		Assert.AreEqual(expected: "[\"value\"]", DataModelConverter.ToJson(array));
		Assert.AreEqual(expected: "{\"key\":\"value\"}", DataModelConverter.ToJson(obj));
		Assert.AreEqual(expected: "[\"value\"]", DataModelConverter.ToJson(forcedArray));
		Assert.AreEqual(expected: "[]", DataModelConverter.ToJson(DataModelList.EmptyArrayMetaType));
		Assert.AreEqual(expected: "{}", DataModelConverter.ToJson(DataModelList.EmptyObjectMetaType));
	}

	[TestMethod]
	public async Task JsonStreamByteSpanAndIndentedOverloadsRoundTripValues()
	{
		var value = new DataModelList { ["text"] = "value", ["number"] = 42, ["flag"] = true };
		var indented = DataModelConverter.ToJson(value, DataModelConverter.JsonOptions.WriteIndented);
		StringAssert.Contains(indented, Environment.NewLine);

		var bytes = DataModelConverter.ToJsonUtf8Bytes(value);
		var fromSpan = DataModelConverter.FromJson(bytes.AsSpan()).AsList();
		Assert.AreEqual(expected: "value", fromSpan["text"].AsString());

		using var syncStream = new MemoryStream();
		DataModelConverter.ToJson(syncStream, value);
		syncStream.Position = 0;
		var fromSyncStream = await DataModelConverter.FromJsonAsync(syncStream);
		Assert.AreEqual(expected: 42d, fromSyncStream.AsList()["number"].AsNumber().ToDouble());

		using var asyncStream = new MemoryStream();
		await DataModelConverter.ToJsonAsync(asyncStream, value, DataModelConverter.JsonOptions.WriteIndented);
		asyncStream.Position = 0;
		var fromAsyncStream = await DataModelConverter.FromJsonAsync(asyncStream);
		Assert.IsTrue(fromAsyncStream.AsList()["flag"].AsBoolean());
	}

	[TestMethod]
	public async Task JsonResourceLoadingUsesUtf8StreamAndNonUtf8ContentPaths()
	{
		const string json = "{\"text\":\"zażółć\"}";
		await using var utf8 = new Resource(
			new MemoryStream(Encoding.UTF8.GetBytes(json)),
			new ContentType("application/json") { CharSet = "utf-8" });
		await using var utf16 = new Resource(
			new MemoryStream(Encoding.Unicode.GetBytes(json)),
			new ContentType("application/json") { CharSet = "utf-16" });

		Assert.AreEqual(expected: "zażółć", (await DataModelConverter.FromJsonContentAsync(utf8)).AsList()["text"].AsString());
		Assert.AreEqual(expected: "zażółć", (await DataModelConverter.FromJsonContentAsync(utf16)).AsList()["text"].AsString());
	}

	[TestMethod]
	public void JsonUndefinedPoliciesAndDateKindsProduceTheirDocumentedShapes()
	{
		var array = new DataModelList();
		array.SetMetaTypeAsArray();
		array.Add(DataModelValue.Undefined);
		array.Add("value");

		Assert.ThrowsExactly<JsonException>(() => DataModelConverter.ToJson(array));
		Assert.AreEqual(expected: "[\"value\"]", DataModelConverter.ToJson(array, DataModelConverter.JsonOptions.UndefinedToSkip));
		Assert.AreEqual(expected: "[null,\"value\"]", DataModelConverter.ToJson(array, DataModelConverter.JsonOptions.UndefinedToNull));

		var obj = new DataModelList();
		obj.SetMetaTypeAsObject();
		obj.Add(key: "missing", DataModelValue.Undefined);
		obj.Add(key: "present", value: "value");

		Assert.AreEqual(expected: "{\"present\":\"value\"}", DataModelConverter.ToJson(obj));
		Assert.AreEqual(expected: "{\"missing\":null,\"present\":\"value\"}", DataModelConverter.ToJson(obj, DataModelConverter.JsonOptions.UndefinedToNull));
		Assert.AreEqual(expected: "{\"present\":\"value\"}", DataModelConverter.ToJson(obj, DataModelConverter.JsonOptions.UndefinedToSkipOrNull));

		var utc = new DateTime(year: 2026, month: 8, day: 7, hour: 1, minute: 2, second: 3, DateTimeKind.Utc);
		var offset = new DateTimeOffset(year: 2026, month: 8, day: 7, hour: 1, minute: 2, second: 3, TimeSpan.FromHours(2));
		var utcRoundTrip = DataModelConverter.FromJson(DataModelConverter.ToJson(new DataModelValue(utc))).AsDateTime();
		var offsetRoundTrip = DataModelConverter.FromJson(DataModelConverter.ToJson(new DataModelValue(offset))).AsDateTime();

		Assert.AreEqual(DataModelDateTimeType.DateTime, utcRoundTrip.Type);
		Assert.AreEqual(utc, utcRoundTrip.ToDateTime());
		Assert.AreEqual(DataModelDateTimeType.DateTimeOffset, offsetRoundTrip.Type);
		Assert.AreEqual(offset, offsetRoundTrip.ToDateTimeOffset());
	}

	[TestMethod]
	public async Task XmlStringByteAndStreamOverloadsRoundTripTypedValues()
	{
		var value = new DataModelList
					{
						["text"] = "value",
						["number"] = 42,
						["flag"] = true,
						["null"] = DataModelValue.Null,
						["undefined"] = DataModelValue.Undefined,
						["date"] = new DateTimeOffset(year: 2026, month: 1, day: 2, hour: 3, minute: 4, second: 5, TimeSpan.FromHours(2))
					};
		var xml = DataModelConverter.ToXml(value, DataModelConverter.XmlOptions.WriteIndented);
		StringAssert.Contains(xml, Environment.NewLine);
		var fromString = DataModelConverter.FromXml(xml).AsList();
		Assert.AreEqual(expected: "value", fromString["text"].AsString());
		Assert.AreEqual(expected: 42d, fromString["number"].AsNumber().ToDouble());
		Assert.IsTrue(fromString["flag"].AsBoolean());
		Assert.AreEqual(DataModelValueType.Null, fromString["null"].Type);
		Assert.IsTrue(fromString["undefined"].IsUndefined);

		var bytes = DataModelConverter.ToXmlUtf8Bytes(value);
		Assert.AreEqual(expected: "value", DataModelConverter.FromXml(bytes.AsSpan()).AsList()["text"].AsString());

		using var syncStream = new MemoryStream();
		DataModelConverter.ToXml(syncStream, value);
		syncStream.Position = 0;
		Assert.IsTrue((await DataModelConverter.FromXmlAsync(syncStream)).AsList()["flag"].AsBoolean());

		using var asyncStream = new MemoryStream();
		await DataModelConverter.ToXmlAsync(asyncStream, value, DataModelConverter.XmlOptions.WriteIndented);
		asyncStream.Position = 0;
		Assert.AreEqual(expected: 42d, (await DataModelConverter.FromXmlAsync(asyncStream)).AsList()["number"].AsNumber().ToDouble());
	}

	[TestMethod]
	public async Task XmlStringByteSyncStreamAndAsyncWriterOverloadsRoundTripTypedValues()
	{
		var value = new DataModelList { ["text"] = "value", ["number"] = 42, ["flag"] = true, ["null"] = DataModelValue.Null };
		var xml = DataModelConverter.ToXml(value, DataModelConverter.XmlOptions.WriteIndented);
		StringAssert.Contains(xml, Environment.NewLine);
		var fromString = DataModelConverter.FromXml(xml).AsList();
		Assert.AreEqual(expected: "value", fromString["text"].AsString());
		Assert.AreEqual(expected: 42d, fromString["number"].AsNumber().ToDouble());

		var bytes = DataModelConverter.ToXmlUtf8Bytes(value);
		Assert.IsTrue(DataModelConverter.FromXml(bytes.AsSpan()).AsList()["flag"].AsBoolean());

		using var syncStream = new MemoryStream();
		DataModelConverter.ToXml(syncStream, value);
		syncStream.Position = 0;
		using var syncReader = new StreamReader(syncStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
		Assert.AreEqual(expected: 42d, DataModelConverter.FromXml(await syncReader.ReadToEndAsync()).AsList()["number"].AsNumber().ToDouble());

		using var asyncStream = new MemoryStream();
		await DataModelConverter.ToXmlAsync(asyncStream, value, DataModelConverter.XmlOptions.WriteIndented);
		Assert.IsTrue(DataModelConverter.FromXml(asyncStream.ToArray().AsSpan()).AsList()["flag"].AsBoolean());
	}

	[TestMethod]
	public void XmlKeyTypeStringBufferAndSpanHelpersCoverScalarShapes()
	{
		Assert.AreEqual(expected: "x", XmlConverter.KeyToPrefixOrDefault(string.Empty));
		Assert.AreEqual(expected: "a b", XmlConverter.NsNameToKey(XmlConverter.XPathElementNamespace, localName: "a_x0020_b"));
		Assert.AreEqual(expected: "1.25", XmlConverter.ToString(new DataModelValue(1.25m)));
		Assert.AreEqual(expected: "item", XmlConverter.KeyToLocalName(key: null));
		Assert.AreEqual(expected: "empty", XmlConverter.KeyToLocalName(string.Empty));
		Assert.AreEqual(expected: "a_x0020_b", XmlConverter.KeyToLocalName("a b"));
		Assert.IsNull(XmlConverter.NsNameToKey(XmlConverter.XPathElementNamespace, localName: "item"));
		Assert.AreEqual(string.Empty, XmlConverter.NsNameToKey(XmlConverter.XPathElementNamespace, localName: "empty"));
		Assert.AreEqual(expected: "a b", XmlConverter.NsNameToKey(string.Empty, localName: "a_x0020_b"));
		Assert.AreEqual(XmlConverter.XPathElementNamespace, XmlConverter.KeyToNamespaceOrDefault(key: null));
		Assert.AreEqual(XmlConverter.XPathElementNamespace, XmlConverter.KeyToNamespaceOrDefault(string.Empty));
		Assert.IsNull(XmlConverter.KeyToNamespaceOrDefault("key"));
		Assert.AreEqual(expected: "x", XmlConverter.KeyToPrefixOrDefault(key: null));
		Assert.IsNull(XmlConverter.KeyToPrefixOrDefault("key"));

		DataModelValue[] values =
		[
			DataModelValue.Undefined,
			DataModelValue.Null,
			new("text"),
			new(42),
			new(4_000_000_000L),
			new(1.25d),
			new(true),
			new(new DateTime(year: 2026, month: 1, day: 2, hour: 3, minute: 4, second: 5, DateTimeKind.Utc)),
			new(new DateTimeOffset(year: 2026, month: 1, day: 2, hour: 3, minute: 4, second: 5, TimeSpan.FromHours(2)))
		];

		foreach (var value in values)
		{
			var buffer = new char[Math.Max(XmlConverter.GetBufferSizeForValue(value), val2: 1)];
			var count = XmlConverter.WriteValueToSpan(value, buffer);
			Assert.AreEqual(XmlConverter.ToString(value), new string(buffer, startIndex: 0, count));
		}

		Assert.AreEqual(expected: "bool", XmlConverter.GetTypeValue(new DataModelValue(true)).AsString());
		Assert.AreEqual(expected: "number", XmlConverter.GetTypeValue(new DataModelValue(1)).AsString());
		Assert.AreEqual(expected: "datetime", XmlConverter.GetTypeValue(new DataModelValue(DateTimeOffset.UtcNow)).AsString());
		Assert.AreEqual(expected: "null", XmlConverter.GetTypeValue(DataModelValue.Null).AsString());
		Assert.AreEqual(expected: "undefined", XmlConverter.GetTypeValue(DataModelValue.Undefined).AsString());
		Assert.ThrowsExactly<InvalidOperationException>([ExcludeFromCodeCoverage]() => XmlConverter.GetTypeValue(new DataModelValue("text")));
	}

	[TestMethod]
	public void ScalarXmlFormattingRejectsListsAndUnknownTypeMarkers()
	{
		DataModelValue list = new DataModelList { "value" };
		Assert.ThrowsExactly<InvalidOperationException>(() => XmlConverter.ToString(list));
		Assert.ThrowsExactly<InvalidOperationException>(() => XmlConverter.GetBufferSizeForValue(list));
		Assert.ThrowsExactly<InvalidOperationException>(() => XmlConverter.WriteValueToSpan(list, new char[20]));
		Assert.ThrowsExactly<InvalidOperationException>(() => XmlConverter.FromXml("<value xmlns:x='http://xtate.net/xpath' x:type='unknown'>text</value>"));
	}

	[TestMethod]
	public async Task EmptyXmlInputReturnsNoValueSynchronouslyAndAsynchronously()
	{
		Assert.IsTrue(XmlConverter.FromXml(string.Empty).IsUndefinedOrNull);
		using var empty = new MemoryStream();
		Assert.IsTrue((await XmlConverter.FromXmlStreamAsync(empty)).IsUndefinedOrNull);
	}

	[TestMethod]
	[DataRow("<a><b><c>1</c></b><d>2</d></a>", "{\"a\":{\"b\":{\"c\":\"1\"},\"d\":\"2\"}}", DisplayName = "element after a nested element")]
	[DataRow("<a><b><c><x>1</x></c></b><d>2</d></a>", "{\"a\":{\"b\":{\"c\":{\"x\":\"1\"}},\"d\":\"2\"}}", DisplayName = "element after a deeper nested element")]
	[DataRow("<a><b><c/></b><d>2</d></a>", "{\"a\":{\"b\":{\"c\":\"\"},\"d\":\"2\"}}", DisplayName = "element after a nested empty element")]
	[DataRow("<a><b></b><d>2</d></a>", "{\"a\":{\"b\":null,\"d\":\"2\"}}", DisplayName = "element after an element without content")]
	[DataRow("<a>\n <b>\n  <c>1</c>\n </b>\n <d>2</d>\n</a>", "{\"a\":{\"b\":{\"c\":\"1\"},\"d\":\"2\"}}", DisplayName = "indented")]
	[DataRow("<a><![CDATA[x&y]]></a>", "{\"a\":\"x\\u0026y\"}", DisplayName = "CDATA section")]
	[DataRow("<a>x<![CDATA[y]]><!-- c -->z</a>", "{\"a\":\"xyz\"}", DisplayName = "text in several nodes")]
	[DataRow("<a><b>1</b></a><c>2</c>", "{\"a\":{\"b\":\"1\"},\"c\":\"2\"}", DisplayName = "fragment")]
	public async Task XmlParserKeepsEveryNode(string xml, string json)
	{
		Assert.AreEqual(json, DataModelConverter.ToJson(DataModelConverter.FromXml(xml)));

		using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
		Assert.AreEqual(json, DataModelConverter.ToJson(await DataModelConverter.FromXmlAsync(stream)));
	}

	[TestMethod]
	public async Task XmlParserKeepsTheOrderOfMixedContent()
	{
		const string xml = "<a>x<b>1</b>y<c>2</c>z</a>";
		string[] expected = [":x", "b:1", ":y", "c:2", ":z"];

		CollectionAssert.AreEqual(expected, Items(DataModelConverter.FromXml(xml)));

		using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
		CollectionAssert.AreEqual(expected, Items(await DataModelConverter.FromXmlAsync(stream)));

		return;

		static string[] Items(DataModelValue value) => value.AsList()["a"].AsList().KeyValues.Select(static pair => pair.Key + ":" + pair.Value.AsString()).ToArray();
	}

	[TestMethod]
	public async Task XmlParserReadsExplicitTypesMetadataEmptyElementsAndAsyncContent()
	{
		const string xml =
			"<root xmlns:x='http://xtate.net/xpath' attr='value'><b x:type='bool'>true</b><n x:type='number'>1.5</n><d x:type='datetime'>2026-01-02T03:04:05+02:00</d><z x:type='null'/><u x:type='undefined'/><empty/></root>";
		var root = DataModelConverter.FromXml(xml).AsList()["root"].AsList();
		Assert.IsTrue(root["b"].AsBoolean());
		Assert.AreEqual(expected: 1.5d, root["n"].AsNumber().ToDouble());
		Assert.AreEqual(DataModelValueType.Null, root["z"].Type);
		Assert.IsTrue(root["u"].IsUndefined);
		Assert.AreEqual(string.Empty, root["empty"].AsString());

		using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
		var asyncRoot = (await DataModelConverter.FromXmlAsync(stream)).AsList()["root"].AsList();
		Assert.IsTrue(asyncRoot["b"].AsBoolean());
		Assert.AreEqual(expected: 1.5d, asyncRoot["n"].AsNumber().ToDouble());
	}

	[TestMethod]
	public void XmlParserReadsExplicitTypesMetadataAndEmptyElementsSynchronously()
	{
		const string xml =
			"<root xmlns:x='http://xtate.net/xpath' attr='value'><b x:type='bool'>true</b><n x:type='number'>1.5</n><d x:type='datetime'>2026-01-02T03:04:05+02:00</d><z x:type='null'/><u x:type='undefined'/><empty/></root>";
		var parsed = DataModelConverter.FromXml(xml).AsList();
		var rootValue = parsed["root"];
		var root = rootValue.AsList();

		Assert.IsNotNull(parsed.GetMetadata("root"));
		Assert.IsTrue(root["b"].AsBoolean());
		Assert.AreEqual(expected: 1.5d, root["n"].AsNumber().ToDouble());
		Assert.AreEqual(DataModelValueType.DateTime, root["d"].Type);
		Assert.AreEqual(DataModelValueType.Null, root["z"].Type);
		Assert.IsTrue(root["u"].IsUndefined);
		Assert.AreEqual(string.Empty, root["empty"].AsString());
	}
}
