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

using System.Xml;
using System.Xml.XPath;
using Xtate.DataTypes;

namespace Xtate.DataModel.XPath.Internal;

public class DataModelXPathNavigator : XPathNavigator
{
	private const int PathFieldCount = 6;

	private Node _path0;

	private Node _path1;

	private Node _path2;

	private Node _path3;

	private Node _path4;

	private Node _path5;

	private int _pathLength;

	private Node[] _pathOther = [];

	public DataModelXPathNavigator(DataModelValue root)
	{
		NameTable = new System.Xml.NameTable();

		PathItem(index: 0) = new Node(root, AdapterFactory.GetDefaultAdapter(root));
	}

	private DataModelXPathNavigator(DataModelXPathNavigator source)
	{
		NameTable = source.NameTable;
		RefusesCycles = source.RefusesCycles;

		ClonePosition(source, this);
	}

	/// <summary>
	///     Going into a list from inside of itself is a failure. A walk over the whole value has no end without it.
	/// </summary>
	public bool RefusesCycles { get; init; }

	private ref Node Parent => ref PathItem(_pathLength - 1);

	private ref Node Current => ref PathItem(_pathLength);

	public override XPathNodeType NodeType => Current.GetNodeType();

	public override string Value => Current.GetValue();

	public override string Name => Current.GetName();

	public override string Prefix => Current.GetPrefix();

	public override string BaseURI => string.Empty;

	public override string NamespaceURI => Current.GetNamespaceUri();

	public override string LocalName => Current.GetLocalName();

	public override bool IsEmptyElement => Current.IsEmptyElement();

	public override XmlNameTable NameTable { get; }

	public DataModelValue DataModelValue => Current.DataModelValue;

	public DataModelList? Metadata => Current.Metadata;

	public override bool HasAttributes => Current.GetFirstAttribute(out _);

	public override bool HasChildren => Current.GetFirstChild(out _);

	private static void ClonePosition(DataModelXPathNavigator source, DataModelXPathNavigator destination)
	{
		var otherCount = source._pathLength - PathFieldCount + 1;

		if (otherCount < 0)
		{
			otherCount = 0;
		}

		var extraLength = destination._pathOther.Length - otherCount;

		if (extraLength >= 0)
		{
			Array.Clear(destination._pathOther, otherCount, extraLength);
		}
		else
		{
			destination._pathOther = new Node[source._pathOther.Length];
		}

		Array.Copy(source._pathOther, destination._pathOther, otherCount);

		for (var i = 0; i < PathFieldCount; i++)
		{
			destination.PathItem(i) = source.PathItem(i);
		}

		destination._pathLength = source._pathLength;
	}

	private ref Node PathItem(int index)
	{
#pragma warning disable IDE0066
		switch (index)
		{
			case 0:  return ref _path0;
			case 1:  return ref _path1;
			case 2:  return ref _path2;
			case 3:  return ref _path3;
			case 4:  return ref _path4;
			case 5:  return ref _path5;
			default: return ref _pathOther[index - PathFieldCount];
		}
#pragma warning restore IDE0066
	}

	public override bool MoveToId(string id) => false;

	public override bool MoveToFirstChild()
	{
		if (RefusesCycles && IsInsideOfItself())
		{
			throw new InvalidOperationException(Resources.Exception_CycleReferenceDetected);
		}

		if (Current.GetFirstChild(out var childNode))
		{
			PushNode(childNode);

			return true;
		}

		return false;
	}

	public override bool MoveToParent()
	{
		if (_pathLength == 0)
		{
			return false;
		}

		PopNode();

		return true;
	}

	public override bool MoveToNext() => _pathLength != 0 && Parent.GetNextChild(ref Current);

	public override bool MoveToPrevious() => _pathLength != 0 && Parent.GetPreviousChild(ref Current);

	public override bool MoveToFirstAttribute()
	{
		if (Current.GetFirstAttribute(out var attributeNode))
		{
			PushNode(attributeNode);

			return true;
		}

		return false;
	}

	public override bool MoveToNextAttribute() => _pathLength != 0 && Parent.GetNextAttribute(ref Current);

	public override bool MoveToFirstNamespace(XPathNamespaceScope namespaceScope)
	{
		if (Current.GetNodeType() != XPathNodeType.Element)
		{
			return false;
		}

		if (Current.GetFirstNamespace(out var namespaceNode))
		{
			PushNode(namespaceNode);

			return true;
		}

		return MoveToInheritedNamespace(_pathLength - 1, namespaceScope, push: true);
	}

	public override bool MoveToNextNamespace(XPathNamespaceScope namespaceScope)
	{
		if (_pathLength == 0 || Current.GetNodeType() != XPathNodeType.Namespace || Current.Adapter == AdapterFactory.XmlnsXmlNodeAdapter)
		{
			return false;
		}

		var elementIndex = _pathLength - 1;

		// The namespace node keeps the metadata of its declaring element, which may be an ancestor of its parent.
		for (var index = elementIndex; index >= 0; index--)
		{
			if (!ReferenceEquals(PathItem(index).Metadata, Current.Metadata))
			{
				continue;
			}

			var namespaceNode = Current;

			while (PathItem(index).GetNextNamespace(ref namespaceNode))
			{
				if (index == elementIndex || !IsNamespaceHidden(namespaceNode.GetLocalName(), index, elementIndex))
				{
					Current = namespaceNode;

					return true;
				}
			}

			return MoveToInheritedNamespace(index - 1, namespaceScope, push: false);
		}

		return false;
	}

	private bool MoveToInheritedNamespace(int ancestorIndex, XPathNamespaceScope namespaceScope, bool push)
	{
		if (namespaceScope == XPathNamespaceScope.Local)
		{
			return false;
		}

		var elementIndex = push ? ancestorIndex + 1 : _pathLength - 1;

		for (var index = ancestorIndex; index >= 0; index--)
		{
			if (!PathItem(index).GetFirstNamespace(out var namespaceNode))
			{
				continue;
			}

			do
			{
				if (!IsNamespaceHidden(namespaceNode.GetLocalName(), index, elementIndex))
				{
					SetNamespaceNode(namespaceNode, push);

					return true;
				}
			}
			while (PathItem(index).GetNextNamespace(ref namespaceNode));
		}

		if (namespaceScope == XPathNamespaceScope.ExcludeXml)
		{
			return false;
		}

		SetNamespaceNode(new Node(DataModelValue.Undefined, AdapterFactory.XmlnsXmlNodeAdapter), push);

		return true;
	}

	// A prefix declared on an ancestor is hidden when an element between the declaring one (exclusive) and the context element (inclusive) redeclares it.
	private bool IsNamespaceHidden(string prefix, int declaringIndex, int elementIndex)
	{
		for (var index = declaringIndex + 1; index <= elementIndex; index++)
		{
			if (!PathItem(index).GetFirstNamespace(out var namespaceNode))
			{
				continue;
			}

			do
			{
				if (namespaceNode.GetLocalName() == prefix)
				{
					return true;
				}
			}
			while (PathItem(index).GetNextNamespace(ref namespaceNode));
		}

		return false;
	}

	private void SetNamespaceNode(Node namespaceNode, bool push)
	{
		if (push)
		{
			PushNode(namespaceNode);
		}
		else
		{
			Current = namespaceNode;
		}
	}

	public override XPathNavigator Clone() => new DataModelXPathNavigator(this);

	public override bool IsSamePosition(XPathNavigator other)
	{
		if (other is not DataModelXPathNavigator navigator)
		{
			return false;
		}

		if (_pathLength != navigator._pathLength)
		{
			return false;
		}

		for (var i = 0; i <= _pathLength; i++)
		{
			if (!PathItem(i).Equals(navigator.PathItem(i)))
			{
				return false;
			}
		}

		return true;
	}

	public override bool MoveTo(XPathNavigator other)
	{
		if (other is not DataModelXPathNavigator navigator)
		{
			return false;
		}

		ClonePosition(navigator, this);

		return true;
	}

	private void PushNode(in Node node)
	{
		_pathLength++;

		if (_pathLength >= PathFieldCount)
		{
			if (_pathOther.Length == 0)
			{
				_pathOther = new Node[4];
			}
			else if (_pathLength - PathFieldCount == _pathOther.Length)
			{
				var newPathOther = new Node[_pathOther.Length * 2];
				Array.Copy(_pathOther, newPathOther, _pathOther.Length);
				_pathOther = newPathOther;
			}
		}

		PathItem(_pathLength) = node;
	}

	private bool IsInsideOfItself()
	{
		if (Current.DataModelValue.AsListOrDefault() is not { } list)
		{
			return false;
		}

		for (var i = 0; i < _pathLength; i++)
		{
			if (ReferenceEquals(PathItem(i).DataModelValue.AsListOrDefault(), list))
			{
				return true;
			}
		}

		return false;
	}

	private void PopNode() => PathItem(_pathLength--) = default;

	internal void FirstChild(IObject valueObject) => AddChildren(valueObject, last: false, clear: false);

	internal void LastChild(IObject valueObject) => AddChildren(valueObject, last: true, clear: false);

	internal void ReplaceChildren(IObject valueObject) => AddChildren(valueObject, last: false, clear: true);

	internal void PreviousSibling(IObject valueObject) => AddSiblings(valueObject, offset: 0, replace: false);

	internal void NextSibling(IObject valueObject) => AddSiblings(valueObject, offset: 1, replace: false);

	internal void Replace(IObject valueObject) => AddSiblings(valueObject, offset: 0, replace: true);

	private void AddSiblings(IObject valueObject, int offset, bool replace)
	{
		Infra.Assert(NodeType == XPathNodeType.Element);

		if (_pathLength == 0)
		{
			return;
		}

		var list = Parent.DataModelValue.AsList();

		if (_pathLength > 1 && ShouldNormalize(Entries(list, replace ? Current.ParentIndex : -1, includeElement: default, valueObject), out var value))
		{
			PopNode();

			SetNewValue(value);
		}
		else
		{
			if (replace)
			{
				list.Remove(Current.ParentIndex);
			}

			AddRange(list, valueObject, Current.ParentIndex + offset);
		}
	}

	private void AddChildren(IObject valueObject, bool last, bool clear)
	{
		Infra.Assert(NodeType == XPathNodeType.Element);

		if (_pathLength == 0)
		{
			if (Current.DataModelValue.AsListOrDefault() is { } rootList)
			{
				if (clear)
				{
					rootList.Clear();
				}

				AddRange(rootList, valueObject, last ? rootList.Count : 0);
			}

			return;
		}

		if (Current.DataModelValue.AsListOrDefault() is { } list)
		{
			if (ShouldNormalize(Entries(clear ? DataModelList.Empty : list, excludeIndex: -1, includeElement: default, valueObject), out var value1))
			{
				SetNewValue(value1);
			}
			else
			{
				if (clear)
				{
					list.Clear();
				}

				AddRange(list, valueObject, last ? list.Count : 0);
			}

			return;
		}

		var includeElement = !clear ? new Element(key: null, Current.DataModelValue) : default;

		if (ShouldNormalize(Entries(DataModelList.Empty, excludeIndex: -1, includeElement, valueObject), out var value2))
		{
			SetNewValue(value2);
		}
		else
		{
			list = [];

			if (!clear && !Current.DataModelValue.IsUndefined)
			{
				list.Add(key: null, Current.DataModelValue, metadata: null);
			}

			AddRange(list, valueObject, last ? list.Count : 0);

			Parent.DataModelValue.AsList().Set(Current.ParentIndex, Current.ParentProperty, list, metadata: null);
		}
	}

	private static IEnumerable<Element> Entries(DataModelList list,
												int excludeIndex,
												Element includeElement,
												IObject? valueObject)
	{
		foreach (var entry in list.Entries)
		{
			if (entry.Index != excludeIndex)
			{
				yield return new Element(entry.Key, entry.Value);
			}
		}

		if (!includeElement.Value.IsUndefined)
		{
			yield return includeElement;
		}

		if (valueObject is null)
		{
			yield break;
		}

		if (valueObject is XPathObject { Type: XPathObjectType.NodeSet } xPathObject)
		{
			foreach (DataModelXPathNavigator navigator in xPathObject.AsIterator())
			{
				var key = navigator.NodeType == XPathNodeType.Element ? navigator.LocalName : null;

				yield return new Element(key, navigator.Current.DataModelValue);
			}
		}
		else
		{
			yield return new Element(key: null, DataModelValue.FromObject(valueObject));
		}
	}

	private static void AddRange(DataModelList list, IObject valueObject, int start)
	{
		if (valueObject is XPathObject { Type: XPathObjectType.NodeSet } xPathObject)
		{
			foreach (DataModelXPathNavigator navigator in xPathObject.AsIterator())
			{
				var key = XmlConverter.NsNameToKey(navigator.NamespaceURI, navigator.LocalName);
				var metadata = new DataModelValue(navigator.Current.Metadata).CloneAsWritable().AsListOrDefault();
				list.Insert(start++, key, navigator.Current.DataModelValue.CloneAsWritable(), metadata);
			}

			return;
		}

		var value = DataModelValue.FromObject(valueObject);

		if (value.AsListOrDefault() is { } arr)
		{
			foreach (var entry in arr.Entries)
			{
				list.Insert(start++, entry.Key, entry.Value.CloneAsWritable(), entry.Metadata?.CloneAsWritable());
			}
		}
		else
		{
			list.Insert(start, key: null, value, metadata: null);
		}
	}

	public override void DeleteSelf()
	{
		if (_pathLength == 0)
		{
			return;
		}

		var list = Parent.DataModelValue.AsList();

		if (_pathLength > 1 && ShouldNormalize(Entries(list, Current.ParentIndex, includeElement: default, valueObject: null), out var value))
		{
			PopNode();

			SetNewValue(value);
		}
		else
		{
			list.Remove(Current.ParentIndex);
		}
	}

	private static bool ShouldNormalize(IEnumerable<Element> enumerable, out DataModelValue value)
	{
		using var enumerator = enumerable.GetEnumerator();

		if (!enumerator.MoveNext())
		{
			value = DataModelValue.Undefined;

			return true;
		}

		var element = enumerator.Current;

		if (element.Key is null && element.Value.Type != DataModelValueType.List && !enumerator.MoveNext())
		{
			value = element.Value;

			return true;
		}

		value = DataModelValue.Undefined;

		return false;
	}

	private void SetNewValue(in DataModelValue value)
	{
		if (_pathLength == 0)
		{
			return;
		}

		var list = Parent.DataModelValue.AsList();

		var includeElement = new Element(Current.ParentProperty, value);

		// The top-level list has no parent to collapse into, so normalization must stop below it.
		if (_pathLength > 1 && ShouldNormalize(Entries(list, Current.ParentIndex, includeElement, valueObject: null), out var value1))
		{
			PopNode();

			SetNewValue(value1);
		}
		else
		{
			list.Set(Current.ParentIndex, Current.ParentProperty, value, Current.Metadata);
		}
	}

	public override void CreateAttribute(string? prefix,
										 string localName,
										 string? namespaceUri,
										 string? value)
	{
		Infra.RequiresNonEmptyString(localName);

		Infra.Assert(NodeType == XPathNodeType.Element);

		if (_pathLength == 0)
		{
			return;
		}

		var list = Parent.DataModelValue.AsList();
		list.TryGet(Current.ParentIndex, out var entry);

		if (entry.Metadata is not null)
		{
			AddAttribute(entry.Metadata, localName, value, namespaceUri, prefix);
		}
		else
		{
			var metadata = new DataModelList { string.Empty, string.Empty };

			AddAttribute(metadata, localName, value, namespaceUri, prefix);

			list.Set(entry.Index, entry.Key, entry.Value, metadata);
		}
	}

	private static void AddAttribute(DataModelList metadata,
									 string name,
									 string? value,
									 string? namespaceUri,
									 string? prefix)
	{
		metadata.Add(name);
		metadata.Add(value ?? string.Empty);
		metadata.Add(prefix ?? string.Empty);
		metadata.Add(namespaceUri ?? string.Empty);
	}

	public override void SetValue(string value)
	{
		if (_pathLength > 0)
		{
			Parent.DataModelValue.AsList().Set(Current.ParentIndex, Current.ParentProperty, value, metadata: null);
		}
	}

	private readonly struct Element(string? key, in DataModelValue value)
	{
		public readonly string? Key = key;

		public readonly DataModelValue Value = value;
	}

	internal readonly struct Node(
		in DataModelValue value,
		NodeAdapter adapter,
		int parentCursor = -1,
		int parentIndex = -1,
		string? parentProperty = null,
		DataModelList? metadata = null)
	{
		public readonly NodeAdapter Adapter = adapter;

		public readonly DataModelValue DataModelValue = value;

		public readonly DataModelList? Metadata = metadata;

		public readonly int ParentCursor = parentCursor;

		public readonly int ParentIndex = parentIndex;

		public readonly string? ParentProperty = parentProperty;

		public bool Equals(Node node) => ParentCursor >= 0 ? ParentCursor == node.ParentCursor : DataModelValue == node.DataModelValue;

		public XPathNodeType GetNodeType() => Adapter.GetNodeType();

		public string GetValue() => Adapter.GetValue(this);

		public string GetName() => Adapter.GetName(this);

		public string GetPrefix() => Adapter.GetPrefix(this);

		public string GetNamespaceUri() => Adapter.GetNamespaceUri(this);

		public string GetLocalName() => Adapter.GetLocalName(this);

		public bool IsEmptyElement() => Adapter.IsEmptyElement(this);

		public bool GetFirstChild(out Node childNode) => Adapter.GetFirstChild(this, out childNode);

		public bool GetNextChild(ref Node childNode) => Adapter.GetNextChild(this, ref childNode);

		public bool GetPreviousChild(ref Node childNode) => Adapter.GetPreviousChild(this, ref childNode);

		public bool GetFirstAttribute(out Node attributeNode) => Adapter.GetFirstAttribute(this, out attributeNode);

		public bool GetNextAttribute(ref Node attributeNode) => Adapter.GetNextAttribute(this, ref attributeNode);

		public bool GetFirstNamespace(out Node namespaceNode) => Adapter.GetFirstNamespace(this, out namespaceNode);

		public bool GetNextNamespace(ref Node namespaceNode) => Adapter.GetNextNamespace(this, ref namespaceNode);
	}
}
