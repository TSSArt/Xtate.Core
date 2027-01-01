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
///     The records of <see cref="OnDemandStateMachineScopeManager" />: a resume that fails is told once, whatever the step
///     it fails at, and a machine that ends or is suspended and cannot be cleaned up is told with its session.
/// </summary>
[TestClass]
public class OnDemandLogRecordsTest
{
	private const int ResumeFailedEventId = 15602;

	private const int NothingKeptEventId = 15603;

	private const int HandOverFailedEventId = 15606;

	private const int LeaveEndedFailedEventId = 15607;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="entered" /></onentry>
								       <transition event="go" target="f" />
								     </state>
								     <final id="f"><onentry><log label="fin" /></onentry></final>
								   </scxml>
								   """;

	private const string WithDelayedEvent = """
											<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
											  <state id="s">
											    <onentry><send event="late" delay="3600s" /></onentry>
											    <transition event="late" />
											  </state>
											</scxml>
											""";

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ResumeThatFailsInTheTree_IsLoggedOnceAsAnError()
	{
		await using var run = await Suspended(session: @"log-resume-fails-in-tree", Machine);
		run.Storage.FailRead = (partition, key) => partition == run.Partition && key == @"smd";

		await Assert.ThrowsAsync<Exception>(async () => await run.Trees.ResumeTree(run.SessionId));

		AssertOneProblem(run.Recorder, Level.Error, ResumeFailedEventId, run.SessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ResumeThatFailsBeforeTheTree_IsLoggedOnceAsAnError()
	{
		await using var run = await Suspended(session: @"log-resume-fails-before-tree", Machine);
		run.Storage.FailRead = (partition, key) => partition == run.Partition && key == @"sec";

		await Assert.ThrowsAsync<Exception>(async () => await run.Trees.ResumeTree(run.SessionId));

		AssertOneProblem(run.Recorder, Level.Error, ResumeFailedEventId, run.SessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ResumeOfAMachineThatKeepsNothing_IsLoggedOnceAsAWarning()
	{
		await using var run = await Suspended(session: @"log-resume-nothing-kept", Machine);
		await run.Inner.RemoveTransactionalStorage(run.Partition, section: null, key: @"sec");

		await Assert.ThrowsExactlyAsync<PersistenceException>(async () => await run.Trees.ResumeTree(run.SessionId));

		AssertOneProblem(run.Recorder, Level.Warning, NothingKeptEventId, run.SessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ResumeOfAMachineInMemoryOfAnotherHost_IsLoggedOnceAsAWarning()
	{
		await using var run = await Suspended(session: @"log-resume-another-host", Machine);

		// The directory still names the root; another host claims the tree before this one does.
		run.Shared.OnClaim = static _ => throw new StateMachineInAnotherHostException("The state machine is in memory of another host.");

		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(async () => await run.Trees.ResumeTree(run.SessionId));

		AssertOneProblem(run.Recorder, Level.Warning, ResumeFailedEventId, run.SessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task SuspendedMachineWhoseDelayedEventsAreNotTakenOver_IsLoggedAsAnErrorWithItsSession()
	{
		var run = await Start(session: @"log-hand-over-fails", WithDelayedEvent);
		await using var _ = run;
		run.Shared.Refuses = true;

		try
		{
			await run.Trees.SuspendTree(run.SessionId);
		}
		catch (Exception)
		{
			// The failure is also in the result of the machine.
		}

		try
		{
			await run.Result.GetResult();
		}
		catch (Exception)
		{
			// The machine did not suspend: its events are not taken over.
		}

		AssertOneProblem(run.Recorder, Level.Error, HandOverFailedEventId, run.SessionId);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EndedMachineWhoseStorageIsNotRemoved_IsLoggedAsAnErrorWithItsSession()
	{
		var run = await Start(session: @"log-leave-ended-fails", Machine);
		await using var _ = run;
		run.Storage.FailRemoveAll = partition => partition == run.Partition;

		await run.Dispatcher.Dispatch(run.SessionId, new IncomingEvent(new EventEntity(@"go")) { Type = EventType.External }, CancellationToken.None);

		try
		{
			await run.Result.GetResult();
		}
		catch (Exception)
		{
			// The failure is also in the result of the machine.
		}

		AssertOneProblem(run.Recorder, Level.Error, LeaveEndedFailedEventId, run.SessionId);
	}

	private static void AssertOneProblem(LogRecorder<OnDemandStateMachineScopeManager> recorder,
										 Level level,
										 int eventId,
										 SessionId sessionId)
	{
		var problem = recorder.Records.Single(record => record.Level is Level.Warning or Level.Error);

		Assert.AreEqual(level, problem.Level);
		Assert.AreEqual(eventId, problem.EventId);
		Assert.Contains(sessionId.Value, problem.Message!);
	}

	/// <summary>A machine that was started, suspended, and is not in memory.</summary>
	private static async Task<Run> Suspended(string session, string scxml)
	{
		var run = await Start(session, scxml);

		await run.Trees.SuspendTree(run.SessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => run.Result.GetResult().AsTask());

		// What happened before this point is not the subject of the test.
		run.Recorder.Records.Clear();

		return run;
	}

	private static async Task<Run> Start(string session, string scxml)
	{
		var sessionId = SessionId.FromString(session);
		var inner = new StateMachinePersistenceTest.TestStorage();
		var storage = new FaultingStorage(inner);
		var recorder = new LogRecorder<OnDemandStateMachineScopeManager>();
		var shared = new SharedServicesRecorder();
		var labels = new Labels();
		var options = Mock.Of<IPersistenceOptions>(o => o.PersistenceLevel == PersistenceLevel.StableState);

		var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																								 {
																									 services.AddConstant<IStorageProvider>(storage);
																									 services.AddConstant(options);
																									 services.AddConstant<ILogController>(labels);
																									 services.AddConstant<ILogger<OnDemandStateMachineScopeManager>>(recorder);
																									 shared.AddTo(services);
																								 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var started = await scopeManager.Start(new ScxmlStringStateMachine(scxml) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: @"entered", scxml == Machine ? 1 : 0);

		return new Run(container, host, sessionId)
			   {
				   Inner = inner,
				   Storage = storage,
				   Recorder = recorder,
				   Shared = shared,
				   Result = started,
				   Trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>(),
				   Dispatcher = await container.GetRequiredService<IStateMachineDispatcher>()
			   };
	}

	private sealed class Run(Container container, IPersistedStateMachineHost host, SessionId sessionId) : IAsyncDisposable
	{
		public SessionId SessionId => sessionId;

		public string Partition => "sm-" + sessionId;

		public required StateMachinePersistenceTest.TestStorage Inner { get; init; }

		public required FaultingStorage Storage { get; init; }

		public required LogRecorder<OnDemandStateMachineScopeManager> Recorder { get; init; }

		public required SharedServicesRecorder Shared { get; init; }

		public required StateMachineResult Result { get; init; }

		public required IOnDemandStateMachineScopeManager Trees { get; init; }

		public required IStateMachineDispatcher Dispatcher { get; init; }

	#region Interface IAsyncDisposable

		public async ValueTask DisposeAsync()
		{
			Storage.FailRead = null;
			Storage.FailRemoveAll = null;

			await host.Stop();
			await container.DisposeAsync();
		}

	#endregion
	}

	/// <summary>The storage fails where a test says, like a damaged or unreachable disk.</summary>
	private sealed class FaultingStorage(IStorageProvider inner) : IStorageProvider
	{
		/// <summary>The partition and the key of a storage of a root.</summary>
		public Func<string?, string, bool>? FailRead { get; set; }

		public Func<string?, bool>? FailRemoveAll { get; set; }

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key) =>
			section is null && FailRead?.Invoke(partition, key) == true ? throw new IOException(@"The storage cannot be read.") : inner.GetTransactionalStorage(partition, section, key);

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) =>
			section is null && FailRemoveAll?.Invoke(partition) == true ? throw new IOException(@"The storage cannot be removed.") : inner.RemoveAllTransactionalStorage(partition, section);

	#endregion
	}
}
