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
///     A suspended machine is resumed, but reading its persisted definition fails once (a transient storage error). The
///     failed start is cleaned up like the end of a machine: its storage is removed and it is unregistered, so the next
///     resume does not find it.
/// </summary>
[TestClass]
public class FailedResumeKeepsStorageDefectTest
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
	[DoNotParallelize]
	[Timeout(30000)]
	[Ignore(
		"A resume that throws removes the persisted machine: StateMachineScopeManager.Run calls Cleanup for the failed Start, and PersistedStateMachineScopeManager.Cleanup unregisters the session and calls StorageManager.RemoveStorage for every exception except StateMachineSuspendedException, so the next resume does not find the machine.")]
	public async Task FailedResume_KeepsStorageForNextAttempt()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"failed-resume-keeps-storage");
		var partition = "sm-" + sessionId;
		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

			await labels.WaitFor(label: @"entered", count: 1);

			await host.Suspend();

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}

		Assert.IsTrue(storageProvider.ContainsPartition(partition));

		var failingStorage = new FailOnceStorage(storageProvider, partition);

		await using (var failingContainer = CreateContainer(failingStorage, persistenceOptions, labels))
		{
			// The resume starts when the host is created (the scope manager resumes the registered machines on init).
			await Assert.ThrowsAsync<Exception>(async () =>
												{
													var host = await failingContainer.GetRequiredService<IStateMachineHost>();
													await host.Start();
												});
		}

		Assert.IsTrue(storageProvider.ContainsPartition(partition), message: "The failed resume removed the storage of the machine.");

		var enteredBefore = labels.Count(@"entered");

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			await labels.WaitFor(label: @"entered", enteredBefore + 1);

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);

			await labels.WaitFor(label: @"fin", count: 1);

			await host.Stop();
		}
	}

	private static Container CreateContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);
																			 services.AddConstant<ILogController>(labels);
																		 });

	/// <summary>Fails the first read of the persisted definition of the machine, like a transient I/O error.</summary>
	private sealed class FailOnceStorage(IStorageProvider inner, string failingPartition) : IStorageProvider
	{
		private int _failed;

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string key)
		{
			if (partition == failingPartition && key == @"smd" && Interlocked.Exchange(ref _failed, value: 1) == 0)
			{
				throw new IOException(@"Transient storage failure.");
			}

			return inner.GetTransactionalStorage(partition, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string key) => inner.RemoveTransactionalStorage(partition, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition) => inner.RemoveAllTransactionalStorage(partition);

	#endregion
	}
}
