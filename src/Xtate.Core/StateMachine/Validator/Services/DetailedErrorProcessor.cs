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

namespace Xtate.StateMachine.Validator.Services;

/// <summary>
///     Aggregates all errors and throw single exception with previously added errors
/// </summary>
[InstantiatedByIoC]
public class DetailedErrorProcessor(SessionId? sessionId) : IErrorProcessor
{
	private ImmutableArray<ErrorItem>.Builder? _errors;

#region Interface IErrorProcessor

	public bool HasErrors => _errors is not null;

	public void ThrowIfErrors(Exception? cause = null)
	{
		if (_errors is { } errors)
		{
			_errors = null;

			throw new StateMachineValidationException(errors.ToImmutable(), sessionId, cause);
		}
	}

	void IErrorProcessor.AddError(ErrorItem errorItem)
	{
		Infra.Requires(errorItem);

		(_errors ??= ImmutableArray.CreateBuilder<ErrorItem>()).Add(errorItem);
	}

#endregion
}
