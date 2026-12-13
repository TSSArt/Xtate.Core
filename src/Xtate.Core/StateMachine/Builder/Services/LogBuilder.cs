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

using Xtate.Logging;
using Xtate.StateMachine.Builder.Internal;

namespace Xtate.StateMachine.Builder.Services;

[InstantiatedByIoC]
public class LogBuilder : BuilderBase, ILogBuilder
{
	private IValueExpression? _expression;

	private string? _label;

	private Level _level;

#region Interface ILogBuilder

	public ILog Build() => new LogEntity { Ancestor = Ancestor, Level = _level, Label = _label, Expression = _expression };

	public void SetLevel(Level level)
	{
		Infra.RequiresValidEnum(level);

		_level = level;
	}

	public void SetLabel(string label)
	{
		Infra.RequiresNonEmptyString(label);

		_label = label;
	}

	public void SetExpression(IValueExpression expression)
	{
		Infra.Requires(expression);

		_expression = expression;
	}

#endregion
}
