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

using System.Text;

namespace Xtate.StateMachine.Validator;

/// <summary>
///     The errors found in a state machine. The inner exception is <paramref name="innerException" />, or else the cause
///     of the
///     first error that has one.
/// </summary>
public class StateMachineValidationException(ImmutableArray<ErrorItem> validationMessages, SessionId? sessionId = null, Exception? innerException = null)
	: XtateException(GetMessage(validationMessages), innerException ?? GetCause(validationMessages))
{
	public SessionId? SessionId { get; } = sessionId;

	public ImmutableArray<ErrorItem> ValidationMessages { get; } = validationMessages;

	private static Exception? GetCause(ImmutableArray<ErrorItem> validationMessages)
	{
		if (!validationMessages.IsDefaultOrEmpty)
		{
			foreach (var error in validationMessages)
			{
				if (error.Exception is { } exception)
				{
					return exception;
				}
			}
		}

		return null;
	}

	private static string? GetMessage(ImmutableArray<ErrorItem> validationMessages)
	{
		if (validationMessages.IsDefaultOrEmpty)
		{
			return null;
		}

		if (validationMessages.Length == 1)
		{
			return validationMessages[0].ToString();
		}

		var sb = new StringBuilder();
		var index = 1;

		foreach (var error in validationMessages)
		{
			if (index > 1)
			{
				sb.AppendLine();
			}

			sb.Append(Res.Format(Resources.Exception_StateMachineValidationExceptionMessage, index++, validationMessages.Length, error));
		}

		return sb.ToString();
	}
}
