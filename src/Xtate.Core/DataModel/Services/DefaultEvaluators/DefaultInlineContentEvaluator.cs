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

using Xtate.DataTypes;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.StateMachine;

namespace Xtate.DataModel.Services;

[InstantiatedByIoC]
public class DefaultInlineContentEvaluator(IInlineContent inlineContent) : InlineContentEvaluator(inlineContent)
{
	private const int ParseFailedEventId = 12101;

	private DataModelValue _contentValue;

	private Exception? _parseException;

	public required Deferred<ILogger<DefaultInlineContentEvaluator>> Logger { private get; [SetByIoC] init; }

	public override async ValueTask<IObject> EvaluateObject()
	{
		// A failed parse is not repeated: the value stays undefined and the failure is recorded once for the element.
		if (_contentValue.IsUndefined && _parseException is null)
		{
			try
			{
				_contentValue = ParseToDataModel();
			}
			catch (Exception exception)
			{
				_parseException = exception;

				var logger = await Logger().ConfigureAwait(false);
				await logger.LogContentParseFailure(ParseFailedEventId, this, exception).ConfigureAwait(false);
			}

			_contentValue.MakeDeepConstant();
		}

		return _contentValue;
	}

	protected virtual DataModelValue ParseToDataModel() => DataModelValue.FromString(base.Value);
}
