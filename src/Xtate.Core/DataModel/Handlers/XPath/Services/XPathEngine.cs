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
using System.Xml.XPath;
using Xtate.DataModel.XPath.Internal;
using Xtate.DataTypes;

namespace Xtate.DataModel.XPath.Services;

[InstantiatedByIoC]
public class XPathEngine(IDataModelController? dataModelController)
{
	private readonly DataModelList _root = dataModelController?.DataModel ?? [];

	public object GetVariable(string name)
	{
		Infra.RequiresNonEmptyString(name);

		if (!_root.ContainsKey(name, caseInsensitive: false))
		{
			throw new ExecutionException(Res.Format(Resources.Exception_VariableIsNotDefined, name));
		}

		return CreateIterator(_root, name);
	}

	private static XPathNodeIterator CreateIterator(DataModelList list, string key)
	{
		var navigator = new DataModelXPathNavigator(list);

		navigator.MoveToFirstChild();

		while (navigator.Name != key)
		{
			var moved = navigator.MoveToNext();

			Infra.Assert(moved);
		}

		return new XPathSingleElementIterator(navigator);
	}

	public async ValueTask<XPathObject> EvalObject(XPathCompiledExpression compiledExpression, bool stripRoots)
	{
		Infra.Requires(compiledExpression);

		var value = await Evaluate(compiledExpression).ConfigureAwait(false);

		if (stripRoots && value is XPathNodeIterator iterator)
		{
			value = new XPathStripRootsIterator(iterator);
		}

		return new XPathObject(value);
	}

	public async ValueTask Assign(XPathCompiledExpression compiledLeftExpression,
								  XPathAssignType assignType,
								  string? attributeName,
								  IObject rightValue)
	{
		Infra.Requires(compiledLeftExpression);
		Infra.Requires(rightValue);

		var result = await Evaluate(compiledLeftExpression).ConfigureAwait(false);

		if (result is not XPathNodeIterator iterator)
		{
			throw new ExecutionException(Res.Format(Resources.Exception_AssignLocationDoesNotSelectNodes, compiledLeftExpression.Expression));
		}

		// The nodes are selected before the first one changes.
		var navigators = iterator.Cast<DataModelXPathNavigator>().ToList();

		if (navigators.Count == 0)
		{
			throw new ExecutionException(Res.Format(Resources.Exception_AssignLocationDoesNotSelectNodes, compiledLeftExpression.Expression));
		}

		foreach (var navigator in navigators)
		{
			Assign(navigator, assignType, attributeName, rightValue);
		}
	}

	private async ValueTask<object> Evaluate(XPathCompiledExpression compiledExpression)
	{
		var xPathExpression = await compiledExpression.GetXPathExpression().ConfigureAwait(false);

		var result = new DataModelXPathNavigator(_root).Evaluate(xPathExpression);

		Infra.NotNull(result);

		return result;
	}

	private static void Assign(DataModelXPathNavigator navigator,
							   XPathAssignType assignType,
							   string? attributeName,
							   IObject valueObject)
	{
		switch (assignType)
		{
			case XPathAssignType.ReplaceChildren:
				navigator.ReplaceChildren(valueObject);

				break;

			case XPathAssignType.FirstChild:
				navigator.FirstChild(valueObject);

				break;

			case XPathAssignType.LastChild:
				navigator.LastChild(valueObject);

				break;

			case XPathAssignType.PreviousSibling:
				navigator.PreviousSibling(valueObject);

				break;

			case XPathAssignType.NextSibling:
				navigator.NextSibling(valueObject);

				break;

			case XPathAssignType.Replace:
				navigator.Replace(valueObject);

				break;

			case XPathAssignType.Delete:
				navigator.DeleteSelf();

				break;

			case XPathAssignType.AddAttribute:
				Infra.NotNull(attributeName);
				var value = Convert.ToString(valueObject.ToObject(), CultureInfo.InvariantCulture);
				navigator.CreateAttribute(string.Empty, attributeName, string.Empty, value ?? string.Empty);

				break;

			default:
				throw Infra.Unmatched(assignType);
		}
	}

	[SuppressMessage(category: "ReSharper", checkId: "MemberCanBeMadeStatic.Global")]
	public string GetName(XPathCompiledExpression compiledExpression)
	{
		Infra.Requires(compiledExpression);

		return compiledExpression.Expression;
	}

	/// <summary>Declares the variable the location names, unless the data model has it already (SCXML, 4.6).</summary>
	public void DeclareVariable(XPathCompiledExpression compiledExpression)
	{
		Infra.Requires(compiledExpression);

		if (compiledExpression.VariableName is { } name && !_root.ContainsKey(name, caseInsensitive: false))
		{
			_root[name] = DataModelValue.Undefined;
		}
	}
}
