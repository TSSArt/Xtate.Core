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
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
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

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     How an invoke of a persisted state machine goes through a suspend and a resume, seen from the state machine, the
///     service and the log: a service that can be resumed (<see cref="IResumableExternalService" />) restores its
///     execution state before it runs again, and only then; one that cannot ends with an error event; an invoke that is
///     cancelled by the suspend is suspended and kept, and one that is cancelled otherwise ends as without persistence.
/// </summary>
[TestClass]
public class PersistedInvokeResumeContractTest
{
	private const int NotResumableEventId = 15911;

	private const int SuspendedEventId = 15912;

	private const string ResumableType = "urn:test:resume-contract-resumable";

	private const string WaitingType = "urn:test:resume-contract-waiting";

	private const string NotResumableType = "urn:test:resume-contract-not-resumable";

	private static string Machine(string type) =>
		$"""
		 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="main">
		   <state id="main" initial="working">
		     <transition event="ping"><log label="pong" /></transition>
		     <state id="working">
		       <invoke type="{type}" />
		       <transition event="leave" target="resting" />
		       <transition event="error" target="resting"><log label="error" /></transition>
		       <transition event="done.invoke" target="resting"><log label="done" /></transition>
		     </state>
		     <state id="resting">
		       <onentry><log label="resting" /></onentry>
		       <transition event="enter" target="working" />
		     </state>
		   </state>
		 </scxml>
		 """;

	[TestMethod]
	[Timeout(60000)]
	public async Task ResumableService_RestoresItsExecutionStateBeforeItRunsAgainAfterAResume_AndNotWhenItsInvokeStartsAnew()
	{
		var run = new Run("resume-contract-resumable");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine(ResumableType));
			await run.Calls.WaitFor(count: 1);

			CollectionAssert.AreEqual(new[] { "run" }, run.Calls.All);

			await host.Suspend();
			await host.Recorder.WaitFor(SuspendedEventId);

			// Cancelled by the suspend: the invoke is suspended, which is no failure of it.
			var suspended = host.Records.Single(record => record.EventId == SuspendedEventId);
			Assert.AreEqual(Level.Debug, suspended.Level);
			Assert.IsFalse(host.Records.Any(record => record.Level is Level.Warning or Level.Error));
		}

		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
		Assert.AreEqual(expected: 0, run.Labels.Count("done"));

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await run.Calls.WaitFor(count: 3);

			CollectionAssert.AreEqual(new[] { "run", "restore", "run" }, run.Calls.All);

			// The state is left and entered again: its invoke starts anew, and restores nothing.
			await host.Send("leave");
			await run.Labels.WaitFor(label: "resting", count: 1);
			await host.Send("enter");
			await run.Calls.WaitFor(count: 4);

			CollectionAssert.AreEqual(new[] { "run", "restore", "run", "run" }, run.Calls.All);
			Assert.IsFalse(host.Records.Any(record => record.EventId is SuspendedEventId or NotResumableEventId));

			await host.Suspend();
		}

		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
		Assert.AreEqual(expected: 0, run.Labels.Count("done"));
	}

	/// <summary>A service that lives as long as its invoke returns when it is destroyed: that is no end of the invoke.</summary>
	[TestMethod]
	[Timeout(60000)]
	public async Task ServiceThatReturnsWhenTheSuspendDestroysIt_RunsAgainAfterTheResume()
	{
		var run = new Run("resume-contract-waiting");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine(WaitingType));
			await run.Calls.WaitFor(count: 1);
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await run.Calls.WaitFor(count: 3);
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { "run", "restore", "run" }, run.Calls.All);
		Assert.AreEqual(expected: 0, run.Labels.Count("done"));
		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task ServiceThatCannotBeResumed_EndsWithAnErrorEventAfterAResume_IsLoggedAsAWarning_AndIsNotKept()
	{
		var run = new Run("resume-contract-not-resumable");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine(NotResumableType));
			await run.Calls.WaitFor(count: 1);
			await host.Suspend();
			await host.Recorder.WaitFor(SuspendedEventId);

			Assert.AreEqual(Level.Debug, host.Records.Single(record => record.EventId == SuspendedEventId).Level);
		}

		Assert.AreEqual(expected: 0, run.Labels.Count("error"));

		await using (var host = await run.StartHost())
		{
			await run.Labels.WaitFor(label: "error", count: 1);
			await run.Labels.WaitFor(label: "resting", count: 1);

			var record = host.Records.Single(record => record.Level is Level.Warning or Level.Error);
			Assert.AreEqual(Level.Warning, record.Level);
			Assert.AreEqual(NotResumableEventId, record.EventId);
			Assert.Contains(substring: "NotResumableService", record.Message!);

			await host.Suspend();
		}

		// The invoke ended with the error: the host started next has nothing to start again.
		await using (var host = await run.StartHost())
		{
			await host.Resumed();

			Assert.IsFalse(host.Records.Any(record => record.EventId == NotResumableEventId));

			await host.Suspend();
		}

		// The service ran once, before the suspend; after it, it neither ran nor restored anything.
		CollectionAssert.AreEqual(new[] { "run" }, run.Calls.All);
		Assert.AreEqual(expected: 1, run.Labels.Count("error"));
		Assert.AreEqual(expected: 0, run.Labels.Count("done"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task InvokeCancelledWithoutASuspend_EndsWithAnErrorEventAsWithoutPersistence_AndIsNotKept()
	{
		var run = new Run("resume-contract-cancelled");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine(ResumableType));
			await run.Calls.WaitFor(count: 1);

			run.Calls.Last.Cancel();
			await run.Labels.WaitFor(label: "error", count: 1);
			await run.Labels.WaitFor(label: "resting", count: 1);

			Assert.IsFalse(host.Records.Any(record => record.EventId == SuspendedEventId), message: "The invoke is suspended though nothing was suspended.");

			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { "run" }, run.Calls.All);
		Assert.AreEqual(expected: 1, run.Labels.Count("error"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task InvokeThatEnded_SendsDoneAndIsNotStartedAgainAfterAResume()
	{
		var run = new Run("resume-contract-done");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine(ResumableType));
			await run.Calls.WaitFor(count: 1);

			run.Calls.Last.Complete();
			await run.Labels.WaitFor(label: "done", count: 1);
			await run.Labels.WaitFor(label: "resting", count: 1);
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { "run" }, run.Calls.All);
		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
	}

	/// <summary>
	///     One state machine and what outlives the hosts it runs in: its storage, its labels and the calls of its
	///     services.
	/// </summary>
	private sealed class Run(string session)
	{
		private readonly StateMachinePersistenceTest.TestStorage _storage = new();

		public Labels Labels { get; } = new();

		public Calls Calls { get; } = new();

		public async Task<Host> StartHost()
		{
			var recorder = new LogRecorder<PersistedExternalServiceController>();
			var container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																							 {
																								 services.AddConstant<IStorageProvider>(_storage);
																								 services.AddConstant(
																									 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																								 services.AddConstant<ILogController>(Labels);
																								 services.AddConstant<ILogger<PersistedExternalServiceController>>(recorder);
																								 services.AddConstant(Calls);
																								 services.AddType<ResumableService>();
																								 services.AddImplementation<ResumableService.Provider>().For<IExternalServiceProvider>();
																								 services.AddType<WaitingService>();
																								 services.AddImplementation<WaitingService.Provider>().For<IExternalServiceProvider>();
																								 services.AddType<NotResumableService>();
																								 services.AddImplementation<NotResumableService.Provider>().For<IExternalServiceProvider>();
																							 });

			var host = await container.GetRequiredService<IStateMachineHost>();
			await host.Start();

			return new Host(container, SessionId.FromString(session), Labels, recorder);
		}
	}

	/// <summary>A host over the storage of the run. It resumes the state machine when it starts.</summary>
	private sealed class Host(
		Container container,
		SessionId sessionId,
		Labels labels,
		LogRecorder<PersistedExternalServiceController> recorder) : IAsyncDisposable
	{
		public LogRecorder<PersistedExternalServiceController> Recorder => recorder;

		/// <summary>What the controllers of the invokes of this host wrote to the log so far.</summary>
		public (Level Level, int EventId, string? Message, object? Entity)[] Records
		{
			get
			{
				lock (recorder.Records)
				{
					return [.. recorder.Records];
				}
			}
		}

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => container.DisposeAsync();

	#endregion

		public async Task StartMachine(string scxml)
		{
			var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

			await scopeManager.Start(new ScxmlStringStateMachine(scxml) { SessionId = sessionId }, SecurityContext.Standard);
		}

		public async Task Send(string name)
		{
			var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
		}

		/// <summary>Waits until the resumed state machine handled an event: by then its invokes were started again.</summary>
		public async Task Resumed()
		{
			var pongs = labels.Count("pong");

			await Send("ping");
			await labels.WaitFor(label: "pong", pongs + 1);
		}

		public async Task Suspend() => await (await container.GetRequiredService<IPersistedStateMachineScopeManager>()).SuspendAll();
	}

	/// <summary>What the runtime called of the services, in order: <c>restore</c> and <c>run</c>.</summary>
	private sealed class Calls
	{
		private readonly List<string> _calls = [];

		private readonly Signal _changed = new();

		private ServiceBase? _last;

		public string[] All
		{
			get
			{
				lock (_calls)
				{
					return [.. _calls];
				}
			}
		}

		/// <summary>The service that ran last.</summary>
		public ServiceBase Last
		{
			get
			{
				lock (_calls)
				{
					return _last ?? throw new InvalidOperationException("No service ran yet.");
				}
			}
		}

		public void Add(string call, ServiceBase? service = null)
		{
			lock (_calls)
			{
				_calls.Add(call);
				_last = service ?? _last;
			}

			_changed.Raise();
		}

		public Task WaitFor(int count) => _changed.WaitFor(() => All.Length >= count, () => $"call #{count}. Calls: {string.Join(separator: ", ", All)}");
	}

	/// <summary>Works until it is told to end, told to cancel itself, or cancelled by the runtime.</summary>
	private abstract class ServiceBase : ExternalServiceBase
	{
		private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public required Calls Calls { protected get; [SetByIoC] init; }

		public void Complete() => _ended.TrySetResult();

		/// <summary>The work is cancelled by the service itself: nobody suspended or left its invoke.</summary>
		public void Cancel() => _ended.TrySetCanceled();

		protected override async ValueTask<DataModelValue> Execute()
		{
			Calls.Add(call: "run", this);

			await await Task.WhenAny(_ended.Task, Task.Delay(Timeout.Infinite, DestroyToken));

			return default;
		}
	}

	[InstantiatedByIoC]
	private sealed class ResumableService : ServiceBase, IResumableExternalService
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<ResumableService>(ResumableType);

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState()
		{
			Calls.Add("restore");

			return default;
		}

	#endregion
	}

	[InstantiatedByIoC]
	private sealed class WaitingService : ServiceBase, IResumableExternalService
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<WaitingService>(WaitingType);

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState()
		{
			Calls.Add("restore");

			return default;
		}

	#endregion

		protected override ValueTask<DataModelValue> Execute()
		{
			Calls.Add(call: "run", this);

			return WaitForDestroy();
		}
	}

	[InstantiatedByIoC]
	private sealed class NotResumableService : ServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<NotResumableService>(NotResumableType);
	}
}
