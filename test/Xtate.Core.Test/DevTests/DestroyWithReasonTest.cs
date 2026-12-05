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
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     Whoever destroys a machine can say why: the result of the machine is <see cref="StateMachineDestroyedException" />
///     with that reason as its inner exception.
/// </summary>
[TestClass]
public class DestroyWithReasonTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="idle">
								     <state id="idle"><onentry><log label="idle" /></onentry></state>
								   </scxml>
								   """;

	[TestMethod]
	public async Task TheResultOfADestroyedMachineCarriesTheReasonOfTheCaller()
	{
		var labels = new Labels();
		var sessionId = SessionId.FromString("destroy-with-reason");
		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogController>(labels));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: "idle", count: 1);
		var reason = new InvalidOperationException("the limit of the task is spent");

		await collection.Destroy(sessionId, reason);

		var destroyed = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		Assert.AreSame(reason, destroyed.InnerException);
	}

	[TestMethod]
	public async Task WithoutAReasonTheDestroyedMachineHasNoInnerException()
	{
		var labels = new Labels();
		var sessionId = SessionId.FromString("destroy-without-reason");
		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogController>(labels));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: "idle", count: 1);

		await collection.Destroy(sessionId, reason: null);

		var destroyed = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		Assert.IsNull(destroyed.InnerException);
	}
}
