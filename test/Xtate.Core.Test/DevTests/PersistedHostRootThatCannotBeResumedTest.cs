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
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A host that keeps all its state machines resumes them when it starts
///     (<see cref="PersistedStateMachineScopeManager.ResumeAll" />). One root that cannot be resumed fails the start
///     of the host: the failure is seen at once, it is recorded with the session, and the root stays kept, so a host
///     started once the storage can be read resumes it. The host that resumes on demand differs on purpose: it starts
///     and leaves the tree suspended
///     (<see cref="HostWithoutSharedServicesTest.UnfinishedTreeThatCannotBeResumed_DoesNotHoldUpTheNextOne" />).
/// </summary>
[TestClass]
public class PersistedHostRootThatCannotBeResumedTest
{
	private const int ResumeFailedEventId = 15402;

	private const string Broken = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								    <state id="s">
								      <onentry><log label="broken-entered" /></onentry>
								      <transition event="go" target="f" />
								    </state>
								    <final id="f"><onentry><log label="broken-fin" /></onentry></final>
								  </scxml>
								  """;

	private const string Healthy = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="healthy-entered" /></onentry>
								       <transition event="go" target="f" />
								     </state>
								     <final id="f"><onentry><log label="healthy-fin" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[Timeout(30000)]
	public async Task OneRootCannotBeResumed_TheHostDoesNotStartAndRecordsTheRoot()
	{
		var broken = SessionId.FromString(@"cannot-resume-broken");
		var healthy = SessionId.FromString(@"cannot-resume-healthy");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await KeepSuspended(storageProvider, labels, (broken, Broken, @"broken-entered"), (healthy, Healthy, @"healthy-entered"));

		var failing = new DefinitionCannotBeRead(storageProvider, partition: @"sm-cannot-resume-broken");
		var recorder = new LogRecorder<PersistedStateMachineScopeManager>();

		await using var container = CreateContainer(failing, labels, recorder);
		var host = await container.GetRequiredService<IStateMachineHost>();

		var failure = await Assert.ThrowsAsync<Exception>(async () => await host.Start());

		Assert.IsInstanceOfType<IOException>(failure.GetBaseException());
		var record = recorder.Records.Single(r => r.Level is Level.Error or Level.Warning);
		Assert.AreEqual(ResumeFailedEventId, record.EventId);
		Assert.Contains(substring: "cannot-resume-broken", record.Message ?? string.Empty);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task RootCannotBeResumed_TheHostStartedOnceTheStorageCanBeReadResumesIt()
	{
		var broken = SessionId.FromString(@"cannot-resume-recorded");
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();

		await KeepSuspended(storageProvider, labels, (broken, Broken, @"broken-entered"));

		await using (var failingContainer = CreateContainer(
						 new DefinitionCannotBeRead(storageProvider, partition: @"sm-cannot-resume-recorded"), labels, new LogRecorder<PersistedStateMachineScopeManager>()))
		{
			var host = await failingContainer.GetRequiredService<IStateMachineHost>();

			await Assert.ThrowsAsync<Exception>(async () => await host.Start());
		}

		await using var container = CreateContainer(storageProvider, labels, new LogRecorder<PersistedStateMachineScopeManager>());
		var nextHost = await container.GetRequiredService<IStateMachineHost>();
		await nextHost.Start();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		await dispatcher.Dispatch(broken, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: @"broken-fin", count: 1);

		Assert.AreEqual(expected: 1, labels.Count(@"broken-entered"));
	}

	/// <summary>A host starts the roots and is suspended: they are kept.</summary>
	private static async Task KeepSuspended(IStorageProvider storageProvider, Labels labels, params (SessionId SessionId, string Scxml, string Entered)[] roots)
	{
		await using var container = CreateContainer(storageProvider, labels, new LogRecorder<PersistedStateMachineScopeManager>());
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var results = new List<StateMachineResult>();

		foreach (var (sessionId, scxml, entered) in roots)
		{
			results.Add(await scopeManager.Start(new ScxmlStringStateMachine(scxml) { SessionId = sessionId }, SecurityContext.Standard));
			await labels.WaitFor(entered, count: 1);
		}

		await host.Suspend();

		foreach (var result in results)
		{
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());
		}
	}

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels, LogRecorder<PersistedStateMachineScopeManager> recorder) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogController>(labels);
																			 services.AddConstant<ILogger<PersistedStateMachineScopeManager>>(recorder);
																		 });

	/// <summary>The kept definition of the state machine of the partition cannot be read, like a damaged file.</summary>
	private sealed class DefinitionCannotBeRead(IStorageProvider inner, string partition) : IStorageProvider
	{
	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? requestedPartition, string? section, string key) =>
			requestedPartition == partition && section is null && key == @"smd"
				? throw new IOException(@"The storage cannot be read.")
				: inner.GetTransactionalStorage(requestedPartition, section, key);

		public ValueTask RemoveTransactionalStorage(string? requestedPartition, string? section, string key) => inner.RemoveTransactionalStorage(requestedPartition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? requestedPartition, string? section) => inner.RemoveAllTransactionalStorage(requestedPartition, section);

	#endregion
	}
}
