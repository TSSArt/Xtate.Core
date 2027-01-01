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
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A suspended machine is resumed, but reading its persisted definition fails once (a transient storage error). The
///     machine did not run, so it stays suspended: its storage and registration are kept, and the next resume finds it.
///     An invoked machine is resumed only by the invoke of its parent, which fails with it: nothing of it is kept.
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

	private const string Parent = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								    <state id="s">
								      <invoke id="c" type="scxml">
								        <content>
								          <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w">
								            <state id="w"><onentry><log label="child-entered" /></onentry></state>
								          </scxml>
								        </content>
								      </invoke>
								      <transition event="error" target="failed" />
								    </state>
								    <final id="failed"><onentry><log label="failed" /></onentry></final>
								  </scxml>
								  """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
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

		var failingStorage = new FailOnceStorage(storageProvider, (failing, _) => failing == partition);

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

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			// The host starts once the registered machines are resumed. A resumed machine goes on in its state: it does
			// not enter it again.
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var dispatcher = await secondContainer.GetRequiredService<IStateMachineDispatcher>();
			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);

			await labels.WaitFor(label: @"fin", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(@"entered"));

			await host.Stop();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task FailedResumeOnDemand_KeepsStorageForNextAttempt()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"failed-resume-on-demand-keeps-storage");
		var labels = new Labels();
		var failingStorage = new FailOnceStorage(storageProvider, (failing, _) => failing == "sm-" + sessionId, armed: false);

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(failingStorage);
																												 services.AddConstant(persistenceOptions);
																												 services.AddConstant<ILogController>(labels);
																												 new SharedServicesRecorder().AddTo(services);
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<StateMachineTreeCollection>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", count: 1);

		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => started.GetResult().AsTask());

		failingStorage.Arm();

		await Assert.ThrowsAsync<Exception>(() => scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard).AsTask());

		Assert.IsTrue(storageProvider.ContainsPartition("sm-" + sessionId), message: "The failed resume removed the storage of the machine.");
		Assert.IsNull(trees.Find(sessionId), message: "The machine that did not start is still in its tree.");

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 1, labels.Count(@"entered"));

		await host.Stop();
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task FailedResumeOfInvokedMachine_LeavesNoStorage()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"failed-resume-of-invoked-machine");
		var labels = new Labels();

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await firstContainer.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Parent) { SessionId = sessionId }, SecurityContext.Standard);
			await labels.WaitFor(label: @"child-entered", count: 1);

			await host.Suspend();
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}

		// The resume of the parent succeeds; the resume of the invoked machine fails, so the parent gets an error and ends.
		var failingStorage = new FailOnceStorage(storageProvider, (_, section) => section is not null);

		await using (var secondContainer = CreateContainer(failingStorage, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			await labels.WaitFor(label: @"failed", count: 1);
			await storageProvider.WaitForRemoval("sm-" + sessionId);

			await host.Stop();
		}

		CollectionAssert.AreEqual(
			Array.Empty<string>(), storageProvider.Partitions.Where(IsMachinePartition).ToArray(),
			message: "The storage of the invoked machine is kept, but nothing resumes it again.");
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task FailedResumeOnDemandOfInvokedMachine_LeavesNoStorage()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"failed-resume-on-demand-of-invoked-machine");
		var labels = new Labels();
		var failingStorage = new FailOnceStorage(storageProvider, (_, section) => section is not null, armed: false);

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(failingStorage);
																												 services.AddConstant(persistenceOptions);
																												 services.AddConstant<ILogController>(labels);
																												 new SharedServicesRecorder().AddTo(services);
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		var started = await scopeManager.Start(new ScxmlStringStateMachine(Parent) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"child-entered", count: 1);

		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => started.GetResult().AsTask());

		failingStorage.Arm();

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await resumed.GetResult();

		Assert.AreEqual(expected: 1, labels.Count(@"failed"));
		await storageProvider.WaitForRemoval("sm-" + sessionId);

		CollectionAssert.AreEqual(
			Array.Empty<string>(), storageProvider.Partitions.Where(IsMachinePartition).ToArray(),
			message: "The storage of the invoked machine is kept, but nothing resumes it again.");

		await host.Stop();
	}

	private static bool IsMachinePartition(string? partition) => partition?.StartsWith(value: "sm-", StringComparison.Ordinal) == true;

	private static Container CreateContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);
																			 services.AddConstant<ILogController>(labels);
																		 });

	/// <summary>
	///     Fails the first read of the persisted definition of a machine in a failing partition or section once it is armed,
	///     like a
	///     transient I/O error.
	/// </summary>
	private sealed class FailOnceStorage(IStorageProvider inner, Func<string?, string?, bool> isFailing, bool armed = true) : IStorageProvider
	{
		private int _failed = armed ? 0 : 1;

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			if (isFailing(partition, section) && key == @"smd" && Interlocked.Exchange(ref _failed, value: 1) == 0)
			{
				throw new IOException(@"Transient storage failure.");
			}

			return inner.GetTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion

		public void Arm() => Volatile.Write(ref _failed, value: 0);
	}
}
