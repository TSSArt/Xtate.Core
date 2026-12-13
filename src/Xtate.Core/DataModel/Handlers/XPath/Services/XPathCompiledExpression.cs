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

namespace Xtate.DataModel.XPath.Services;

[InstantiatedByIoC]
public class XPathCompiledExpression
{
	private readonly XPathExpressionContext _expressionContext;

	private readonly XPathExpression _xPathExpression;

	public XPathCompiledExpression(string expression,
								   IXmlNamespacesInfo? xmlNamespacesInfo,
								   Func<IXmlNamespacesInfo?, XPathExpressionContext> xPathExpressionContextFactory)
	{
		_expressionContext = xPathExpressionContextFactory(xmlNamespacesInfo);
		_xPathExpression = XPathExpression.Compile(expression, _expressionContext);
	}

	public XPathResultType ReturnType => _xPathExpression.ReturnType;

	public string Expression => _xPathExpression.Expression;

	/// <summary>The name of the variable when the expression is nothing but a variable: <c>$name</c> or <c>name</c>.</summary>
	public string? VariableName
	{
		get
		{
			var name = Expression is ['$', .. var variable] ? variable : Expression;

			return name.Length > 0 && XmlConvert.IsStartNCNameChar(name[0]) && name.All(XmlConvert.IsNCNameChar) ? name : null;
		}
	}

	public async ValueTask<XPathExpression> GetXPathExpression()
	{
		await _expressionContext.EnsureInitialized().ConfigureAwait(false);

		return _xPathExpression;
	}
}
