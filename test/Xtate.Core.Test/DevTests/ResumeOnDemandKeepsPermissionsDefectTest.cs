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
///     A state machine that is resumed when the host is asked to keeps the permissions it was started with: whoever
///     resumes it cannot give it more.
/// </summary>
[TestClass]
public class ResumeOnDemandKeepsPermissionsDefectTest
{
	private const string Sender = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								    <state id="s">
								      <transition event="go"><send event="hello" target="#_scxml_resume-permissions-b" /></transition>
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
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task StateMachineResumedWithWiderPermissions_KeepsThoseItWasStartedWith()
	{
		var sessionA = SessionId.FromString(@"resume-permissions-a");
		var sessionB = SessionId.FromString(@"resume-permissions-b");
		var labels = new Labels();

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(new StateMachinePersistenceTest.TestStorage());
																												 services.AddConstant(
																													 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel ==
																														 PersistenceLevel.StableState));
																												 services.AddConstant<IStateMachineCentral>(new SuspendedEvents());
																												 services.AddConstant<ILogController>(labels);
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var trees = await container.GetRequiredService<StateMachineTrees>();

		await scopeManager.Start(new ScxmlStringStateMachine(Receiver) { SessionId = sessionB }, SecurityContext.Standard);

		// The sender is started without the permission to send events to other sessions.
		await scopeManager.Start(new ScxmlStringStateMachine(Sender) { SessionId = sessionA }, SecurityContext.Standard);
		await Send(collection, sessionA, name: @"go");
		await Send(collection, sessionA, name: @"mark");
		await labels.WaitFor(label: @"marked", count: 1);

		Assert.AreEqual(expected: 1, labels.Count(@"a-error"));

		await trees.Suspend(sessionA);

		// Resumed by somebody who may send events to other sessions, it still may not.
		await scopeManager.Start(new ResumedStateMachine(sessionA), SecurityContext.Create(SecurityContext.Standard.Permissions | SecurityPermissions.SendEventsToSessions));
		await Send(collection, sessionA, name: @"go");
		await Send(collection, sessionA, name: @"mark");
		await labels.WaitFor(label: @"marked", count: 2);

		Assert.AreEqual(expected: 2, labels.Count(@"a-error"));
		Assert.AreEqual(expected: 0, labels.Count(@"b-hello"));
	}

	private static ValueTask Send(IStateMachineCollection collection, SessionId sessionId, string name) =>
		collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
}
