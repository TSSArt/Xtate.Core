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

using System.IO;
using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     The next host removes storage left behind by a root that ended without resuming the root.
/// </summary>
[TestClass]
public class PersistedHostEndedMachineCleanupDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="entered" /></onentry>
								       <transition event="go" target="f" />
								     </state>
								     <final id="f"><onentry><log label="fin" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[Timeout(60000)]
	public async Task StorageOfEndedRootIsNotRemoved_TheHostStartedNextRemovesIt()
	{
		var sessionId = SessionId.FromString(@"ended-root-storage-not-removed");
		var inner = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await EndWhileTheRemovalFails(inner, labels, sessionId);

		Assert.IsTrue(inner.ContainsPartition(@"sm-ended-root-storage-not-removed"), message: "The removal did not fail: the test proves nothing.");

		await using var container = CreateContainer(inner, labels);
		var host = await container.GetRequiredService<IStateMachineHost>();
		await host.Start();

		Assert.IsFalse(inner.ContainsPartition(@"sm-ended-root-storage-not-removed"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task StorageOfEndedRootIsNotRemoved_TheHostStartedNextDoesNotResumeIt()
	{
		var sessionId = SessionId.FromString(@"ended-root-not-resumed");
		var inner = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await EndWhileTheRemovalFails(inner, labels, sessionId);

		await using var container = CreateContainer(inner, labels);
		var host = await container.GetRequiredService<IStateMachineHost>();
		await host.Start();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		await Assert.ThrowsAsync<Exception>(() => dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None)
															.AsTask());
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));
		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
	}

	private static async Task EndWhileTheRemovalFails(StateMachinePersistenceTest.TestStorage inner, Labels labels, SessionId sessionId)
	{
		await using var container = CreateContainer(new RemovalFailsOnce(inner), labels);
		var host = await container.GetRequiredService<IStateMachineHost>();
		await host.Start();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 1);
		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);

		// The failure of the removal is in the result of the machine.
		await Assert.ThrowsExactlyAsync<IOException>(() => result.GetResult().AsTask());
	}

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogController>(labels);
																		 });

	/// <summary>The first removal of the storage of a state machine fails, like a transient I/O error.</summary>
	private sealed class RemovalFailsOnce(IStorageProvider inner) : IStorageProvider
	{
		private int _failed;

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key) => inner.GetTransactionalStorage(partition, section, key);

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) =>
			Interlocked.Exchange(ref _failed, value: 1) == 0 ? ValueTask.FromException(new IOException(@"Transient storage failure.")) : inner.RemoveAllTransactionalStorage(partition, section);

	#endregion
	}
}
