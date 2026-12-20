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
using Xtate.Core.Test.UnitTests;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging.Provider;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>A host that is disposed without a stop or a suspend ends its state machines and deletes nothing that they keep.</summary>
[TestClass]
public class HostDisposedWithoutSuspendTest
{
	private const int ResumedAllEventId = 15403;

	private const string Waiting = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s"><transition event="never" target="f" /></state>
								     <final id="f" />
								   </scxml>
								   """;

	[TestMethod]
	[Timeout(30000)]
	public async Task PersistedStateMachine_IsSuspendedAndResumedByTheNextHost()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var first = CreateContainer(storageProvider, new RecordingLog());
		var scopeManager = await first.GetRequiredService<IStateMachineScopeManager>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = SessionId.FromString(@"disposed-host") }, SecurityContext.Standard);

		await first.DisposeAsync();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());

		var log = new RecordingLog();

		await using var second = CreateContainer(storageProvider, log);
		var secondScopeManager = await second.GetRequiredService<IPersistedStateMachineScopeManager>();
		await secondScopeManager.ResumeAll();

		Assert.Contains(substring: "Resumed: [1]", log.Single(ResumedAllEventId).Message!);

		await secondScopeManager.SuspendAll();
	}

	private static Container CreateContainer(IStorageProvider storageProvider, RecordingLog log) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogProvider>(log);
																		 });
}
