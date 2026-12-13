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

using Xtate.StateMachine.Validator;

namespace Xtate.Interpreter.Services;

public class InterpreterModelGetter
{
	public required InterpreterModelBuilder InterpreterModelBuilder { private get; [SetByIoC] init; }

	public required IErrorProcessor ErrorProcessor { private get; [SetByIoC] init; }

	[CalledByIoC]
	public async ValueTask<IInterpreterModel> GetInterpreterModel()
	{
		IInterpreterModel model;

		try
		{
			model = await InterpreterModelBuilder.BuildModel().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			ThrowIfErrors(ex);

			throw;
		}

		ErrorProcessor.ThrowIfErrors();

		return model;
	}

	// The collected validation errors win over a failed build, but the failure stays as their inner exception.
	private void ThrowIfErrors(Exception buildException)
	{
		try
		{
			ErrorProcessor.ThrowIfErrors();
		}
		catch (StateMachineValidationException validationException) when (!ReferenceEquals(validationException, buildException))
		{
			throw new StateMachineValidationException(validationException.ValidationMessages, validationException.SessionId, buildException);
		}
	}
}
