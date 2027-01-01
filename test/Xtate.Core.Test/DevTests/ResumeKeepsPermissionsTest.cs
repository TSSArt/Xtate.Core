// Copyright © 2019-2027 Sergii Artemenko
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

using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A state machine that a host keeping all its state machines resumes keeps the permissions it was started with,
///     whoever starts it again: they cannot give it more.
/// </summary>
[TestClass]
public class ResumeKeepsPermissionsTest
{
	private const string Sender = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								    <state id="s">
								      <transition event="go"><send event="hello" target="#_scxml_classic-permissions-b" /></transition>
								      <transition event="mark"><log label="marked" /></transition>
								      <transition event="error"><log label="a-error" /></transition>
								    </state>
								  </scxml>
								  """;

	private const string Receiver = """
									<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									  <state id="s">
									    <transition event="hello"><log label="b-hello" /></transition>
									  </state>
									</scxml>
									""";

	[TestMethod]
	[Timeout(30000)]
	public async Task StateMachineStartedAgainWithWiderPermissions_KeepsThoseItWasStartedWith()
	{
		var sessionA = SessionId.FromString(@"classic-permissions-a");
		var sessionB = SessionId.FromString(@"classic-permissions-b");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await using (var container = CreateContainer(storageProvider, labels))
		{
			var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

			// The sender is started without the permission to send events to other sessions.
			await scopeManager.Start(new ScxmlStringStateMachine(Sender) { SessionId = sessionA }, SecurityContext.Standard);

			await (await container.GetRequiredService<IPersistedStateMachineScopeManager>()).SuspendAll();
		}

		// The next host does not know the sender: whoever starts it again chooses the permissions it passes.
		await storageProvider.RemoveTransactionalStorage(partition: @"host", section: null, key: @"ctx");

		await using (var container = CreateContainer(storageProvider, labels))
		{
			var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
			var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

			await scopeManager.Start(new ScxmlStringStateMachine(Receiver) { SessionId = sessionB }, SecurityContext.Standard);
			await scopeManager.Start(new ResumedStateMachine(sessionA), SecurityContext.Create(SecurityContext.Standard.Permissions | SecurityPermissions.SendEventsToSessions));

			await Send(dispatcher, sessionA, name: @"go");
			await Send(dispatcher, sessionA, name: @"mark");
			await labels.WaitFor(label: @"marked", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(@"a-error"));
			Assert.AreEqual(expected: 0, labels.Count(@"b-hello"));

			await (await container.GetRequiredService<IPersistedStateMachineScopeManager>()).SuspendAll();
		}
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task StateMachineThatKeepsNothing_IsNotStartedAgain()
	{
		var sessionId = SessionId.FromString(@"classic-permissions-none");

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), new Labels());

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		await Assert.ThrowsExactlyAsync<PersistenceException>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.FullAccess).AsTask());

		await Assert.ThrowsAsync<Exception>(() => Send(dispatcher, sessionId, name: @"go").AsTask());
	}

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogController>(labels);
																		 });

	private static ValueTask Send(IStateMachineDispatcher dispatcher, SessionId sessionId, string name) =>
		dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
}
