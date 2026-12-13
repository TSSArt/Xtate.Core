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

using Xtate.Class;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine.Validator;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Interpreter;

[TestClass]
public class ModelBuildErrorTest
{
	[TestMethod]
	[Ignore("InterpreterModelBuilder.BuildModel: the error for an unknown transition target has no entity and does not name the target, so the message is just 'Target Id does not exist.'.")]
	public async Task UnknownTransitionTargetErrorNamesTheTarget()
	{
		await using var container = Container.Create<StateMachineProcessorModule>();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var machine = new ScxmlStringStateMachine(
			"""
			<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
			  <state id="start"><transition target="nowhere"/></state>
			</scxml>
			""");

		var exception = await Assert.ThrowsAsync<Exception>(async () => await scopeManager.Execute(machine, SecurityContext.Standard));

		var validation = Flatten(exception).OfType<StateMachineValidationException>().Single();

		StringAssert.Contains(validation.Message, "nowhere");
	}

	private static IEnumerable<Exception> Flatten(Exception exception)
	{
		for (var current = exception; current is not null; current = current.InnerException)
		{
			yield return current;
		}
	}
}
