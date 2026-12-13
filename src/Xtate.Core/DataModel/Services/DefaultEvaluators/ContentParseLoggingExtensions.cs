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
using Xtate.Ancestor.Extensions;
using Xtate.Logging;
using Xtate.StateMachine.Internal;

namespace Xtate.DataModel.Services;

/// <summary>The record that content of a data model element could not be parsed, shared by the evaluators of content.</summary>
internal static class ContentParseLoggingExtensions
{
	/// <summary>
	///     Writes the element, its position in the document and the type of the exception. The exception itself stays out:
	///     the message of a parser often quotes the content.
	/// </summary>
	public static ValueTask LogContentParseFailure<TSource>(this ILogger<TSource> logger,
															int eventId,
															object evaluator,
															Exception exception)
	{
		var entityId = evaluator.UseAncestor.Is(out IDebugEntityId? id) ? id.EntityId : null;
		var hasLineInfo = evaluator.UseAncestor.Is<IXmlLineInfo>(out var lineInfo) && lineInfo.HasLineInfo();
		var line = hasLineInfo ? lineInfo!.LineNumber : 0;
		var position = hasLineInfo ? lineInfo!.LinePosition : 0;

		return logger.Write(
			Level.Warning,
			eventId,
			$@"Content could not be parsed, the value is undefined. Entity: [{entityId:@entityId}], Line: [{line:@line}], Position: [{position:@position}], Exception: [{exception.GetType().Name:@exceptionType}]");
	}
}
