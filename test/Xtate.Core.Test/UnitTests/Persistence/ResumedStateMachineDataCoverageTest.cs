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

using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class ResumedStateMachineDataCoverageTest
{
	/// <summary>
	///     The services a resumed machine invokes ask for its host data and inherited invoke data from their own scopes. They
	///     must get the one instance of the machine: a reader of the storage created in their scope would read and dispose the
	///     storage of that scope.
	/// </summary>
	[TestMethod]
	public async Task AScopeBelowAResumedMachineGetsTheDataOfTheMachine()
	{
		var stateMachine = new ResumedStateMachine(SessionId.FromString("resumed"));

		await using var container = Container.Create(stateMachine.AddServices);

		var hostData = await container.GetRequiredService<IStateMachineHostData>();
		var invokeData = await container.GetRequiredService<IStateMachineInheritedInvokeData>();
		var scopeFactory = await container.GetRequiredService<IServiceScopeFactory>();

		await using var scope = scopeFactory.CreateScope();

		var hostDataInScope = await scope.ServiceProvider.GetRequiredService<IStateMachineHostData>();
		var invokeDataInScope = await scope.ServiceProvider.GetRequiredService<IStateMachineInheritedInvokeData>();

		Assert.IsInstanceOfType<ResumedStateMachineData>(hostData);
		Assert.AreSame(hostData, hostDataInScope);
		Assert.AreSame<object>(hostData, invokeData);
		Assert.AreSame(invokeData, invokeDataInScope);
	}
}
