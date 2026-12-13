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
using Xtate.StateMachine.Validator.Services;

namespace Xtate.Core.Test.UnitTests.StateMachine.Validator;

[TestClass]
public class ErrorProcessorCauseTest
{
	[TestMethod]
	[Ignore("DefaultErrorProcessor.AddError: the StateMachineValidationException it throws has no InnerException, so the stack and the cause of the error item are lost")]
	public void DefaultErrorProcessor_ErrorWithCause_ThrowsExceptionWithThatCause()
	{
		var cause = new FormatException("invalid expression");
		IErrorProcessor processor = new DefaultErrorProcessor();

		var exception = Assert.ThrowsExactly<StateMachineValidationException>(() => processor.AddError(new ErrorItem(typeof(ErrorProcessorCauseTest), message: "error", cause)));

		Assert.AreSame(cause, exception.InnerException);
	}

	[TestMethod]
	[Ignore("DetailedErrorProcessor.ThrowIfErrors: the StateMachineValidationException it throws has no InnerException, so the stack and the cause of the error item are lost")]
	public void DetailedErrorProcessor_ErrorWithCause_ThrowsExceptionWithThatCause()
	{
		var cause = new FormatException("invalid expression");
		var processor = new DetailedErrorProcessor(sessionId: null);
		((IErrorProcessor)processor).AddError(new ErrorItem(typeof(ErrorProcessorCauseTest), message: "error", cause));

		var exception = Assert.ThrowsExactly<StateMachineValidationException>(processor.ThrowIfErrors);

		Assert.AreSame(cause, exception.InnerException);
	}
}
