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
///     A host that keeps all its state machines keeps, with a root, the permissions it was started with. A new root that
///     is started with the session of a kept one is refused, as the host that resumes on demand does
///     (<see cref="SharedStorageHostTest.NewStartOverSuspendedSession_IsRefusedAndWhatIsKeptStays" />): it would take the
///     place, and replace the permissions, of the kept state machine.
/// </summary>
[TestClass]
public class PersistedHostNewRootOverKeptSessionDefectTest
{
	private const string Kept = """
								<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								  <state id="s"><onentry><log label="kept-entered" /></onentry></state>
								</scxml>
								""";

	private const string Intruder = """
									<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									  <state id="s"><onentry><log label="intruder-entered" /></onentry></state>
									</scxml>
									""";

	[TestMethod]
	[Timeout(30000)]
	public async Task NewRootWithTheSessionOfAKeptRootThatIsNotResumedYet_IsRefused()
	{
		var sessionId = SessionId.FromString(@"kept-session-new-root-refused");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await KeepSuspended(storageProvider, labels, sessionId);

		await using var container = CreateContainer(storageProvider, labels);
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => scopeManager.Start(new ScxmlStringStateMachine(Intruder) { SessionId = sessionId }, SecurityContext.FullAccess)
																					 .AsTask());
		Assert.AreEqual(expected: 0, labels.Count(@"intruder-entered"));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task NewRootWithTheSessionOfAKeptRootThatIsNotResumedYet_LeavesTheKeptPermissions()
	{
		var sessionId = SessionId.FromString(@"kept-session-permissions-stay");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await KeepSuspended(storageProvider, labels, sessionId);

		await using var container = CreateContainer(storageProvider, labels);
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await StartRefusedOrNot(scopeManager, sessionId);

		Assert.AreEqual(
			SecurityPermissions.RunIoBoundTasks | SecurityPermissions.LoadExternalResources | SecurityPermissions.SendExternalEvents | SecurityPermissions.InvokeNetworkServices,
			await KeptPermissionsOf(container, sessionId));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task NewRootWithTheSessionOfARootSuspendedWithItsHost_LeavesTheKeptPermissions()
	{
		var sessionId = SessionId.FromString(@"suspended-session-permissions-stay");
		var labels = new Labels();

		await using var container = CreateContainer(new StateMachinePersistenceTest.TestStorage(), labels);
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Kept) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"kept-entered", count: 1);
		await (await container.GetRequiredService<IPersistedStateMachineScopeManager>()).SuspendAll();
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());

		await StartRefusedOrNot(scopeManager, sessionId);

		Assert.AreEqual(
			SecurityPermissions.RunIoBoundTasks | SecurityPermissions.LoadExternalResources | SecurityPermissions.SendExternalEvents | SecurityPermissions.InvokeNetworkServices,
			await KeptPermissionsOf(container, sessionId));
	}

	/// <summary>Starts a new root with full access over the session. Whether the start is refused is asked by another test.</summary>
	private static async Task StartRefusedOrNot(IStateMachineScopeManager scopeManager, SessionId sessionId)
	{
		try
		{
			await scopeManager.Start(new ScxmlStringStateMachine(Intruder) { SessionId = sessionId }, SecurityContext.FullAccess);
		}
		catch (Exception)
		{
			// Refused, or failed for another reason: what is kept is asked next.
		}
	}

	private static async Task<SecurityPermissions?> KeptPermissionsOf(Container container, SessionId sessionId)
	{
		var keptRoot = await container.GetRequiredService<KeptRoot>();

		return (await keptRoot.Restore(new ResumedStateMachine(sessionId)))?.Permissions;
	}

	/// <summary>A host starts the root with the standard permissions and is suspended: the root is kept.</summary>
	private static async Task KeepSuspended(IStorageProvider storageProvider, Labels labels, SessionId sessionId)
	{
		await using var container = CreateContainer(storageProvider, labels);
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Kept) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"kept-entered", count: 1);
		await (await container.GetRequiredService<IPersistedStateMachineScopeManager>()).SuspendAll();
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
	}

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogController>(labels);
																		 });
}
