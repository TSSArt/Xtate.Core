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
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.StateMachine;
using Xtate.StateMachineFluentBuilder.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A state machine with an action given as code of the host has no definition that the storage can keep: the host
///     that resumes it has the machine in its container.
/// </summary>
[TestClass]
public class RuntimeActionPersistenceTest
{
	[TestMethod]
	[Timeout(60000)]
	public async Task MachineWithARuntimeAction_IsResumedByTheNextHostThatHasIt()
	{
		var sessionId = SessionId.FromString("runtime-action-resumed");
		var storage = new CrashStorage();

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(new RuntimeStateMachine(MachineWithRuntimeAction()) { SessionId = sessionId });
			await host.States.WaitFor(state: "Waiting", count: 1);
			await host.Suspend(result);
		}

		await using var resumed = new PersistedTestHost(storage, configure: services => services.AddConstant(MachineWithRuntimeAction()));
		await resumed.Resume();
		await resumed.States.WaitFor(state: "Waiting", count: 1);
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task MachineWithARuntimeAction_IsNotResumedByAHostThatDoesNotHaveIt()
	{
		var sessionId = SessionId.FromString("runtime-action-missing");
		var storage = new CrashStorage();

		await using (var host = new PersistedTestHost(storage))
		{
			var result = await host.Start(new RuntimeStateMachine(MachineWithRuntimeAction()) { SessionId = sessionId });
			await host.States.WaitFor(state: "Waiting", count: 1);
			await host.Suspend(result);
		}

		await using var resumed = new PersistedTestHost(storage);

		var failure = await Assert.ThrowsAsync<Exception>(async () => await resumed.Resume());

		Assert.IsInstanceOfType<PersistenceException>(failure.GetBaseException());
	}

	private static IStateMachine MachineWithRuntimeAction()
	{
		var services = new ServiceCollection();
		services.AddModule<StateMachineFluentBuilderModule>();
		var fluentBuilder = services.BuildProvider().GetRequiredServiceSync<StateMachineFluentBuilder.StateMachineFluentBuilder>();

		return fluentBuilder.BeginState((Identifier)"a")
							.AddOnEntry([ExcludeFromCodeCoverage]() => { })
							.EndState()
							.Build();
	}
}
