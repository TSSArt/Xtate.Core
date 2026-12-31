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

using System.Reflection;
using System.Xml.XPath;
using Xtate.DataModel.XPath.Internal;
using Xtate.DataTypes;

// ReSharper disable StringLiteralTypo

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class XPathNodeAdapterCoverageTest
{
	[TestMethod]
	[Ignore("ElementNodeAdapter.GetBufferSizeForValue follows a list that contains itself until the stack overflows, which ends the process")]
	public void TextOfAnElementThatContainsItselfEnds()
	{
		var list = new DataModelList { { "a", "1" } };
		list.Add(key: "self", list);

		Assert.ThrowsExactly<InvalidOperationException>(() => new DataModelXPathNavigator(list).Value);
	}

	[TestMethod]
	public void NodeAdapterDefaultsReturnEmptyValuesAndNoRelatedNodes()
	{
		var adapter = new DefaultNodeAdapter();
		var node = new DataModelXPathNavigator.Node(new DataModelValue("value"), adapter);
		Span<char> buffer = stackalloc char[8];

		Assert.AreEqual(XPathNodeType.Root, node.GetNodeType());
		Assert.AreEqual(string.Empty, node.GetValue());
		Assert.AreEqual(expected: 0, adapter.GetBufferSizeForValue(node));
		Assert.AreEqual(expected: 0, adapter.WriteValueToSpan(node, buffer));
		Assert.AreEqual(string.Empty, node.GetLocalName());
		Assert.AreEqual(string.Empty, node.GetName());
		Assert.AreEqual(string.Empty, node.GetPrefix());
		Assert.AreEqual(string.Empty, node.GetNamespaceUri());
		Assert.IsTrue(node.IsEmptyElement());
		Assert.IsFalse(node.GetFirstChild(out var related));
		Assert.IsFalse(node.GetNextChild(ref related));
		Assert.IsFalse(node.GetPreviousChild(ref related));
		Assert.IsFalse(node.GetFirstAttribute(out related));
		Assert.IsFalse(node.GetNextAttribute(ref related));
		Assert.IsFalse(node.GetFirstNamespace(out related));
		Assert.IsFalse(node.GetNextNamespace(ref related));
	}

	[TestMethod]
	public void TypeAttributeNodeAdapterExposesXPathTypeMetadataAndValue()
	{
		var adapter = new TypeAttributeNodeAdapter();
		var node = new DataModelXPathNavigator.Node(new DataModelValue("number"), adapter);

		Assert.AreEqual(XPathNodeType.Attribute, node.GetNodeType());
		Assert.AreEqual(XmlConverter.TypeAttributeName, node.GetLocalName());
		Assert.AreEqual(XmlConverter.TypeAttributeName, node.GetName());
		Assert.AreEqual(XmlConverter.XPathElementNamespace, node.GetNamespaceUri());
		Assert.AreEqual(expected: "number", node.GetValue());
	}

	[TestMethod]
	public void XmlnsXmlNodeAdapterExposesBuiltInXmlNamespace()
	{
		var adapter = new XmlnsXmlNodeAdapter();
		var node = new DataModelXPathNavigator.Node(DataModelValue.Undefined, adapter);

		Assert.AreEqual(XPathNodeType.Namespace, node.GetNodeType());
		Assert.AreEqual(expected: "xml", node.GetLocalName());
		Assert.AreEqual(expected: "xml", node.GetName());
		Assert.AreEqual(expected: "http://www.w3.org/XML/1998/namespace", node.GetValue());
	}

	[TestMethod]
	public void NamespaceNodeAdapterUsesParentPropertyAndValue()
	{
		var adapter = new NamespaceNodeAdapter();
		var node = new DataModelXPathNavigator.Node(new DataModelValue("urn:test"), adapter, parentProperty: "prefix");

		Assert.AreEqual(XPathNodeType.Namespace, node.GetNodeType());
		Assert.AreEqual(expected: "prefix", node.GetLocalName());
		Assert.AreEqual(expected: "prefix", node.GetName());
		Assert.AreEqual(expected: "urn:test", node.GetValue());
		Assert.AreEqual(expected: "prefix", typeof(NamespaceNodeAdapter).GetMethod(nameof(NamespaceNodeAdapter.GetLocalName))!.Invoke(adapter, [node]));

		try
		{
			var missingPropertyNode = new DataModelXPathNavigator.Node(new DataModelValue("urn:test"), adapter);
			_ = typeof(NamespaceNodeAdapter).GetMethod(nameof(NamespaceNodeAdapter.GetLocalName))!.Invoke(adapter, [missingPropertyNode]);
			Assert.Fail("A missing namespace parent property did not throw.");
		}
		catch (TargetInvocationException exception)
		{
			Assert.IsInstanceOfType<InvalidOperationException>(exception.InnerException);
		}
	}

	[TestMethod]
	public void AttributeNodeAdapterUsesParentPropertyMetadataAndStringValue()
	{
		var adapter = new AttributeNodeAdapter();
		var metadata = new DataModelList { "local", "stored-value", "prefix", "urn:test" };
		var node = new DataModelXPathNavigator.Node(new DataModelValue("attribute-value"), adapter, parentIndex: 0, parentProperty: "attribute", metadata: metadata);

		Assert.AreEqual(XPathNodeType.Attribute, typeof(AttributeNodeAdapter).GetMethod(nameof(AttributeNodeAdapter.GetNodeType))!.Invoke(adapter, parameters: null));
		Assert.AreEqual(expected: "attribute", typeof(AttributeNodeAdapter).GetMethod(nameof(AttributeNodeAdapter.GetLocalName))!.Invoke(adapter, [node]));
		Assert.AreEqual(expected: "prefix:attribute", node.GetName());
		Assert.AreEqual(expected: "prefix", node.GetPrefix());
		Assert.AreEqual(expected: "urn:test", node.GetNamespaceUri());
		Assert.AreEqual(expected: "attribute-value", node.GetValue());

		var missingPropertyNode = new DataModelXPathNavigator.Node(new DataModelValue("value"), adapter);

		try
		{
			_ = typeof(AttributeNodeAdapter).GetMethod(nameof(AttributeNodeAdapter.GetLocalName))!.Invoke(adapter, [missingPropertyNode]);
			Assert.Fail("A missing parent property did not throw.");
		}
		catch (TargetInvocationException exception)
		{
			Assert.IsInstanceOfType<InvalidOperationException>(exception.InnerException);
		}
	}

	[TestMethod]
	public void AdapterFactorySelectsAdaptersForEverySupportedValueKind()
	{
		DataModelValue[] simpleValues =
		[
			DataModelValue.Undefined,
			DataModelValue.Null,
			new("text"),
			new(12D),
			new(true),
			new(new DateTime(year: 2026, month: 1, day: 2, hour: 3, minute: 4, second: 5, DateTimeKind.Utc))
		];

		foreach (var value in simpleValues)
		{
			Assert.IsInstanceOfType<SimpleTypeNodeAdapter>(AdapterFactory.GetDefaultAdapter(value));
		}

		Assert.IsInstanceOfType<ListNodeAdapter>(AdapterFactory.GetDefaultAdapter(new DataModelValue([])));
		Assert.IsNull(AdapterFactory.GetSimpleTypeAdapter(DataModelValue.Undefined));
		Assert.IsNull(AdapterFactory.GetSimpleTypeAdapter(DataModelValue.Null));
		Assert.IsNull(AdapterFactory.GetSimpleTypeAdapter(new DataModelValue(string.Empty)));
		Assert.IsInstanceOfType<SimpleTypeNodeAdapter>(AdapterFactory.GetSimpleTypeAdapter(new DataModelValue("text")));
		Assert.IsInstanceOfType<SimpleTypeNodeAdapter>(AdapterFactory.GetSimpleTypeAdapter(new DataModelValue(1D)));
		Assert.IsInstanceOfType<SimpleTypeNodeAdapter>(AdapterFactory.GetSimpleTypeAdapter(new DataModelValue(false)));
		Assert.IsInstanceOfType<SimpleTypeNodeAdapter>(AdapterFactory.GetSimpleTypeAdapter(new DataModelValue(new DateTime(year: 1970, month: 1, day: 1))));

		var items = new DataModelList
					{
						DataModelValue.Undefined,
						DataModelValue.Null,
						"text",
						1D,
						true,
						new DateTime(year: 1970, month: 1, day: 1),
						new DataModelList()
					};
		Type[] expectedTypes =
		[
			typeof(ItemNodeAdapter), typeof(ItemNodeAdapter),
			typeof(SimpleTypeItemNodeAdapter), typeof(SimpleTypeItemNodeAdapter),
			typeof(SimpleTypeItemNodeAdapter), typeof(SimpleTypeItemNodeAdapter),
			typeof(ListItemNodeAdapter)
		];

		for (var index = 0; index < expectedTypes.Length; index++)
		{
			Assert.IsTrue(items.TryGet(index, out var entry));
			Assert.AreEqual(expectedTypes[index], AdapterFactory.GetItemAdapter(entry).GetType());
		}

		try
		{
			_ = AdapterFactory.GetSimpleTypeAdapter(new DataModelValue([]));
			Assert.Fail("A list cannot use a simple-type adapter.");
		}
		catch (NotSupportedException) { }
	}

	[TestMethod]
	public void XPathMetadataReturnsEmptyForMissingDataAndStoredStringForPresentData()
	{
		var metadata = new DataModelList { "prefix", "urn:test" };

		Assert.AreEqual(string.Empty, XPathMetadata.GetValue(metadata: null, index: 0, offset: 0));
		Assert.AreEqual(expected: "prefix", XPathMetadata.GetValue(metadata, index: 0, offset: 0));
		Assert.AreEqual(expected: "urn:test", XPathMetadata.GetValue(metadata, index: 0, offset: 1));
		Assert.AreEqual(string.Empty, XPathMetadata.GetValue(metadata, index: 5, offset: 1));
	}

	[TestMethod]
	public void ListAndListItemAdaptersNavigateBothDirectionsAndAggregateTextValues()
	{
		var nested = new DataModelList { ["inner"] = "nested-value" };
		var list = new DataModelList
				   {
					   ["first"] = "one",
					   ["second"] = "two",
					   ["nested"] = nested
				   };
		var parent = new DataModelXPathNavigator.Node(new DataModelValue(list), new ListNodeAdapter());

		Assert.AreEqual(XPathNodeType.Element, parent.GetNodeType());
		Assert.IsFalse(parent.IsEmptyElement());
		Assert.IsTrue(parent.GetFirstChild(out var first));
		Assert.AreEqual(expected: "first", first.GetLocalName());
		Assert.AreEqual(expected: "one", first.GetValue());
		Assert.IsTrue(parent.GetNextChild(ref first));
		Assert.AreEqual(expected: "second", first.GetLocalName());
		var second = first;
		Assert.IsTrue(parent.GetNextChild(ref first));
		Assert.AreEqual(expected: "nested", first.GetLocalName());
		Assert.IsInstanceOfType<ListItemNodeAdapter>(first.Adapter);
		Assert.IsTrue(first.GetFirstChild(out var inner));
		Assert.AreEqual(expected: "inner", inner.GetLocalName());
		Assert.AreEqual(expected: "nested-value", inner.GetValue());
		Assert.IsFalse(first.GetNextChild(ref inner));
		Assert.IsTrue(parent.GetPreviousChild(ref second));
		Assert.AreEqual(expected: "first", second.GetLocalName());

		Assert.AreEqual(expected: "onetwonested-value", parent.GetValue());
		Assert.AreEqual(expected: 18, parent.Adapter.GetBufferSizeForValue(parent));
		Span<char> buffer = stackalloc char[18];
		Assert.AreEqual(expected: 18, parent.Adapter.WriteValueToSpan(parent, buffer));
		Assert.AreEqual(expected: "onetwonested-value", buffer.ToString());

		var empty = new DataModelXPathNavigator.Node(new DataModelValue([]), new ListNodeAdapter());
		Assert.IsTrue(empty.IsEmptyElement());
		Assert.IsFalse(empty.GetFirstChild(out _));
	}

	[TestMethod]
	public void ListItemAdapterNavigatesNestedChildrenBackwardToStart()
	{
		var nested = new DataModelList { ["one"] = "first", ["two"] = "second" };
		var outer = new DataModelList { ["nested"] = nested };
		var parent = new DataModelXPathNavigator.Node(new DataModelValue(outer), new ListNodeAdapter());
		Assert.IsTrue(parent.GetFirstChild(out var nestedNode));
		Assert.IsInstanceOfType<ListItemNodeAdapter>(nestedNode.Adapter);
		Assert.IsTrue(nestedNode.GetFirstChild(out var child));
		Assert.IsTrue(nestedNode.GetNextChild(ref child));
		Assert.AreEqual(expected: "two", child.GetLocalName());

		Assert.IsTrue(nestedNode.GetPreviousChild(ref child));
		Assert.AreEqual(expected: "one", child.GetLocalName());
		Assert.IsFalse(nestedNode.GetPreviousChild(ref child));
	}

	[TestMethod]
	public void ItemAndAttributeAdaptersExposeMetadataAttributesNamespacesAndTypeAttribute()
	{
		var metadata = new DataModelList
					   {
						   "elementPrefix", "urn:element",
						   "attribute", "attribute-value", "a", "urn:attribute",
						   "ns", "urn:declared", string.Empty, XPathMetadata.XmlnsNamespace
					   };
		var item = new DataModelXPathNavigator.Node(new DataModelValue("text"), new ItemNodeAdapter(), parentProperty: "item", metadata: metadata);

		Assert.AreEqual(expected: "item", item.GetLocalName());
		Assert.AreEqual(expected: "elementPrefix", item.GetPrefix());
		Assert.AreEqual(expected: "elementPrefix:item", item.GetName());
		Assert.AreEqual(expected: "urn:element", item.GetNamespaceUri());
		Assert.IsTrue(item.GetFirstAttribute(out var attribute));
		Assert.IsInstanceOfType<AttributeNodeAdapter>(attribute.Adapter);
		Assert.AreEqual(expected: "attribute", attribute.GetLocalName());
		Assert.AreEqual(expected: "a", attribute.GetPrefix());
		Assert.AreEqual(expected: "a:attribute", attribute.GetName());
		Assert.AreEqual(expected: "urn:attribute", attribute.GetNamespaceUri());
		Assert.AreEqual(expected: "attribute-value", attribute.GetValue());
		Assert.IsFalse(item.GetNextAttribute(ref attribute));

		Assert.IsTrue(item.GetFirstNamespace(out var namespaceNode));
		Assert.IsInstanceOfType<NamespaceNodeAdapter>(namespaceNode.Adapter);
		Assert.AreEqual(expected: "ns", namespaceNode.GetLocalName());
		Assert.AreEqual(expected: "urn:declared", namespaceNode.GetValue());
		Assert.IsFalse(item.GetNextNamespace(ref namespaceNode));

		var number = new DataModelXPathNavigator.Node(new DataModelValue(12D), new ItemNodeAdapter(), parentProperty: "number");
		Assert.IsTrue(number.GetFirstAttribute(out var typeAttribute));
		Assert.IsInstanceOfType<TypeAttributeNodeAdapter>(typeAttribute.Adapter);
		Assert.AreEqual(XmlConverter.TypeAttributeName, typeAttribute.GetLocalName());
		Assert.AreEqual(expected: "number", typeAttribute.GetValue());
		Assert.IsFalse(number.GetNextAttribute(ref typeAttribute));
		Assert.IsFalse(number.GetFirstNamespace(out _));
	}

	private sealed class DefaultNodeAdapter : NodeAdapter
	{
		public override XPathNodeType GetNodeType() => XPathNodeType.Root;
	}
}
