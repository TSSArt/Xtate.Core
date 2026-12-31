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
///     What a persisted state machine keeps of its invokes, seen from outside: the invokes that run when the machine is
///     suspended are started again when it is resumed, each with the state its service set last; an invoke that ended,
///     was cancelled or did not start is not. A write of that record that fails changes nothing: what follows, in this
///     host and in the next ones, is as if the failed step was not made. Nothing here depends on how the record is laid
///     out in the storage.
/// </summary>
[TestClass]
public class PersistedInvokesKeptTest
{
	private const string ServiceType = "urn:test:persisted-invokes-kept";

	private const int InvokesNotEndedEventId = 15931;

	private const string None = "(none)";

	/// <summary>Three invokes, <c>a</c>, <c>b</c> and <c>c</c>, that run side by side; each can be left on its own.</summary>
	private static readonly string Machine = $"""
											  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="all">
											    <parallel id="all">
											      <transition event="error"><log label="error" /></transition>
											      <transition event="ping"><log label="pong" /></transition>
											      {Region("a")}
											      {Region("b")}
											      {Region("c")}
											    </parallel>
											  </scxml>
											  """;

	private static string Region(string id) =>
		$"""
		 <state id="{id}" initial="{id}-on">
		   <state id="{id}-on">
		     <invoke id="{id}" type="{ServiceType}" />
		     <transition event="leave.{id}" target="{id}-off" />
		     <transition event="done.invoke.{id}"><log label="{id}-done" /></transition>
		   </state>
		   <state id="{id}-off"><onentry><log label="{id}-off" /></onentry></state>
		 </state>
		 """;

	[TestMethod]
	[Timeout(60000)]
	public async Task InvokesThatRunWhenTheMachineIsSuspended_AreStartedAgainWithTheirLastState_AndThoseThatEndedOrWereCancelledAreNot()
	{
		var run = new Run("persisted-invokes-interleaved");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine);
			var a = await run.Works.Running(invokeId: "a", run: 1);
			var b = await run.Works.Running(invokeId: "b", run: 1);
			var c = await run.Works.Running(invokeId: "c", run: 1);

			await a.SetStep("a1");
			await b.SetStep("b1");
			await c.SetStep("c1");
			await a.SetStep("a2");

			b.Complete();
			await run.Labels.WaitFor(label: "b-done", count: 1);

			await host.Send("leave.c");
			await run.Labels.WaitFor(label: "c-off", count: 1);

			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			var a = await run.Works.Running(invokeId: "a", run: 2);

			await a.SetStep("a3");
			await host.Suspend();
		}

		// What was kept was written anew when the second host opened it: the third one still finds the same.
		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			var a = await run.Works.Running(invokeId: "a", run: 3);

			a.Complete();
			await run.Labels.WaitFor(label: "a-done", count: 1);
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { None, "a2", "a3" }, run.Works.Seen("a"));
		CollectionAssert.AreEqual(new[] { None }, run.Works.Seen("b"));
		CollectionAssert.AreEqual(new[] { None }, run.Works.Seen("c"));
		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
	}

	/// <summary>The state machine has learned that the invoke ended; the suspend comes before this is written.</summary>
	[TestMethod]
	[Timeout(60000)]
	public async Task HostSuspendedWhileTheEndOfAnInvokeIsWritten_TheInvokeIsNotStartedAgain()
	{
		var run = new Run("persisted-invokes-end-held");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine);
			var a = await run.Works.Running(invokeId: "a", run: 1);
			var b = await run.Works.Running(invokeId: "b", run: 1);
			await run.Works.Running(invokeId: "c", run: 1);

			// The suspend ends the other services when it ends the invokes.
			var writing = run.Storage.HoldNextInvokeWrite(b.Ended);
			a.Complete();
			await run.Labels.WaitFor(label: "a-done", count: 1);
			await writing;

			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { None }, run.Works.Seen("a"));
		CollectionAssert.AreEqual(new[] { None, None }, run.Works.Seen("b"));
		CollectionAssert.AreEqual(new[] { None, None }, run.Works.Seen("c"));
	}

	/// <summary>The suspend has closed the queue of the state machine when the service ends: the resumed one learns of it.</summary>
	[TestMethod]
	[Timeout(60000)]
	public async Task InvokeEndsWhenTheSuspendedMachineTakesNoEvent_TheMachineLearnsItAfterTheResumeAndTheInvokeIsNotStartedAgain()
	{
		var run = new Run("persisted-invokes-end-untold");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine);
			var a = await run.Works.Running(invokeId: "a", run: 1);
			await run.Works.Running(invokeId: "b", run: 1);
			await run.Works.Running(invokeId: "c", run: 1);
			await a.SetStep("a1");

			// The state machine is in the middle of a step, so it does not end its invokes yet.
			run.Labels.Hold("pong");
			await host.Send("ping");
			await run.Labels.WaitFor(label: "pong", count: 1);
			var suspend = host.Suspend();

			var written = run.Storage.HoldNextInvokeWrite(Task.CompletedTask);
			a.Complete();
			await written;
			run.Labels.Release();
			await suspend;
		}

		Assert.AreEqual(expected: 0, run.Labels.Count("a-done"));

		await using (var host = await run.StartHost())
		{
			await run.Labels.WaitFor(label: "a-done", count: 1);
			await host.Resumed();
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { None }, run.Works.Seen("a"));
		CollectionAssert.AreEqual(new[] { None, None, None }, run.Works.Seen("b"));
		Assert.AreEqual(expected: 1, run.Labels.Count("a-done"));
		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task ServicesThatFailToBeDisposedOnASuspend_AreToldInTheLogAndEveryInvokeIsStartedAgain()
	{
		var run = new Run("persisted-invokes-dispose-fails");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine);
			(await run.Works.Running(invokeId: "a", run: 1)).FailsToBeDisposed = true;
			(await run.Works.Running(invokeId: "b", run: 1)).FailsToBeDisposed = true;
			(await run.Works.Running(invokeId: "c", run: 1)).FailsToBeDisposed = true;

			await host.Suspend();
		}

		var record = run.ControllerRecords.Records.Single();
		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(InvokesNotEndedEventId, record.EventId);
		Assert.HasCount(expected: 3, Assert.IsInstanceOfType<AggregateException>(record.Entity).InnerExceptions);

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await run.Works.Running(invokeId: "a", run: 2);
			await run.Works.Running(invokeId: "b", run: 2);
			await run.Works.Running(invokeId: "c", run: 2);
			await host.Suspend();
		}
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task InvokeWhoseRecordCannotBeWritten_FailsToStartAndIsNotStartedAgain_AndTheOthersAreKept()
	{
		var run = new Run("persisted-invokes-add-fails");

		await using (var host = await run.StartHost())
		{
			var failed = run.Storage.FailNextInvokeWrite();
			await host.StartMachine(Machine);
			await failed;

			// The first invoke of the document did not start: its machine got an error. The others run.
			await run.Labels.WaitFor(label: "error", count: 1);
			var b = await run.Works.Running(invokeId: "b", run: 1);
			await run.Works.Running(invokeId: "c", run: 1);

			await b.SetStep("b1");
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await run.Works.Running(invokeId: "b", run: 2);
			await run.Works.Running(invokeId: "c", run: 2);
			await host.Suspend();
		}

		CollectionAssert.AreEqual(Array.Empty<string>(), run.Works.Seen("a"));
		CollectionAssert.AreEqual(new[] { None, "b1" }, run.Works.Seen("b"));
		CollectionAssert.AreEqual(new[] { None, None }, run.Works.Seen("c"));
		Assert.AreEqual(expected: 1, run.Labels.Count("error"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task StateOfAnInvokeThatCannotBeWritten_FailsAndLeavesTheOldState_AndTheNextStateIsKept()
	{
		var run = new Run("persisted-invokes-state-fails");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine);
			var a = await run.Works.Running(invokeId: "a", run: 1);
			var b = await run.Works.Running(invokeId: "b", run: 1);
			await run.Works.Running(invokeId: "c", run: 1);

			await a.SetStep("a1");

			var failed = run.Storage.FailNextInvokeWrite();
			await Assert.ThrowsExactlyAsync<IOException>(async () => await a.SetStep("a2"));
			await failed;

			Assert.AreEqual(expected: "a1", a.Step);

			await b.SetStep("b1");
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			var a = await run.Works.Running(invokeId: "a", run: 2);
			await run.Works.Running(invokeId: "b", run: 2);
			await run.Works.Running(invokeId: "c", run: 2);

			Assert.AreEqual(expected: "a1", a.Step);

			// The same after what was kept was written anew.
			var failed = run.Storage.FailNextInvokeWrite();
			await Assert.ThrowsExactlyAsync<IOException>(async () => await a.SetStep("a3"));
			await failed;
			await a.SetStep("a4");
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await run.Works.Running(invokeId: "a", run: 3);
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { None, "a1", "a4" }, run.Works.Seen("a"));
		CollectionAssert.AreEqual(new[] { None, "b1", "b1" }, run.Works.Seen("b"));
		CollectionAssert.AreEqual(new[] { None, None, None }, run.Works.Seen("c"));
		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
	}

	[TestMethod]
	[Timeout(60000)]
	public async Task EndOfAnInvokeThatCannotBeWritten_TheInvokeRunsAgainAfterTheResume_AndWhatFollowedIsKept()
	{
		var run = new Run("persisted-invokes-end-fails");

		await using (var host = await run.StartHost())
		{
			await host.StartMachine(Machine);
			var a = await run.Works.Running(invokeId: "a", run: 1);
			var b = await run.Works.Running(invokeId: "b", run: 1);
			var c = await run.Works.Running(invokeId: "c", run: 1);

			await a.SetStep("a1");
			await b.SetStep("b1");

			var failed = run.Storage.FailNextInvokeWrite();
			a.Complete();
			await run.Labels.WaitFor(label: "a-done", count: 1);
			await failed;

			// What follows the failed write is written as if nothing had failed.
			await b.SetStep("b2");
			c.Complete();
			await run.Labels.WaitFor(label: "c-done", count: 1);

			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			var a = await run.Works.Running(invokeId: "a", run: 2);
			await run.Works.Running(invokeId: "b", run: 2);

			// This time the end is written.
			a.Complete();
			await run.Labels.WaitFor(label: "a-done", count: 2);
			await host.Suspend();
		}

		await using (var host = await run.StartHost())
		{
			await host.Resumed();
			await run.Works.Running(invokeId: "b", run: 3);
			await host.Suspend();
		}

		CollectionAssert.AreEqual(new[] { None, "a1" }, run.Works.Seen("a"));
		CollectionAssert.AreEqual(new[] { None, "b2", "b2" }, run.Works.Seen("b"));
		CollectionAssert.AreEqual(new[] { None }, run.Works.Seen("c"));
		Assert.AreEqual(expected: 0, run.Labels.Count("error"));
	}

	/// <summary>
	///     One state machine and what outlives the hosts it runs in: its storage, its labels and the runs of its
	///     services.
	/// </summary>
	private sealed class Run(string session)
	{
		public Labels Labels { get; } = new();

		public Works Works { get; } = new();

		public LogRecorder<PersistedStateMachineController> ControllerRecords { get; } = new();

		public InvokeWriteFails Storage { get; } = new(new StateMachinePersistenceTest.TestStorage());

		public async Task<Host> StartHost()
		{
			var container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																							 {
																								 services.AddConstant<IStorageProvider>(Storage);
																								 services.AddConstant(
																									 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																								 services.AddConstant<ILogController>(Labels);
																								 services.AddConstant<ILogger<PersistedStateMachineController>>(ControllerRecords);
																								 services.AddConstant(Works);
																								 services.AddType<WorkService>();
																								 services.AddImplementation<WorkService.Provider>().For<IExternalServiceProvider>();
																							 });

			var host = await container.GetRequiredService<IStateMachineHost>();
			await host.Start();

			return new Host(container, SessionId.FromString(session), Labels);
		}
	}

	/// <summary>A host over the storage of the run. It resumes the state machine when it starts.</summary>
	private sealed class Host(Container container, SessionId sessionId, Labels labels) : IAsyncDisposable
	{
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

	/// <summary>The runs of the services, by the id of their invoke: what each run found in its state.</summary>
	private sealed class Works
	{
		private readonly Signal _changed = new();

		private readonly List<(string InvokeId, string Seen, WorkService Service)> _runs = [];

		public void Started(string invokeId, string seen, WorkService service)
		{
			lock (_runs)
			{
				_runs.Add((invokeId, seen, service));
			}

			_changed.Raise();
		}

		/// <summary>What each run of the invoke found in its state, in order.</summary>
		public string[] Seen(string invokeId)
		{
			lock (_runs)
			{
				return [.. _runs.Where(entry => entry.InvokeId == invokeId).Select(entry => entry.Seen)];
			}
		}

		/// <summary>The service of the run of the invoke with this number, from 1, once it runs.</summary>
		public async Task<WorkService> Running(string invokeId, int run)
		{
			await _changed.WaitFor(() => Seen(invokeId).Length >= run, () => $"run #{run} of {invokeId}");

			lock (_runs)
			{
				return _runs.Where(entry => entry.InvokeId == invokeId).ElementAt(run - 1).Service;
			}
		}
	}

	/// <summary>Tells what it found in its state, and works until it is told to end or is cancelled.</summary>
	[InstantiatedByIoC]
	private sealed class WorkService : ExternalServiceBase, IResumableExternalService, IAsyncDisposable
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<WorkService>(ServiceType);

		private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public required IExternalServiceState ExternalServiceState { private get; [SetByIoC] init; }

		public required IExternalServiceInvokeId ExternalServiceInvokeId { private get; [SetByIoC] init; }

		public required Works Works { private get; [SetByIoC] init; }

		public bool FailsToBeDisposed { private get; set; }

		/// <summary>Completes when the work ended or was cancelled.</summary>
		public Task Ended => _ended.Task;

		/// <summary>The step in the state of the invoke now.</summary>
		public string Step => ExternalServiceState.State["step"] is { Type: DataModelValueType.String } step ? step.AsString() : None;

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => FailsToBeDisposed ? throw new InvalidOperationException("disposal failed") : default;

	#endregion

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState() => default;

	#endregion

		public ValueTask SetStep(string step) => ExternalServiceState.SetStateProperty(property: "step", step);

		public void Complete() => _completed.TrySetResult();

		protected override async ValueTask<DataModelValue> Execute()
		{
			Works.Started(ExternalServiceInvokeId.InvokeId.Value, Step, this);

			try
			{
				await await Task.WhenAny(_completed.Task, Task.Delay(Timeout.Infinite, DestroyToken));
			}
			finally
			{
				_ended.SetResult();
			}

			return default;
		}
	}

	/// <summary>The next write of what a state machine keeps of its invokes fails or waits when a test asks for it.</summary>
	private sealed class InvokeWriteFails(IStorageProvider inner) : IStorageProvider
	{
		private TaskCompletionSource? _fails;

		private (TaskCompletionSource Started, Task Until)? _held;

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			var storage = await inner.GetTransactionalStorage(partition, section, key);

			return key == "inv" ? new InvokeStorage(this, storage) : storage;
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion

		/// <summary>The next write fails once, like a transient I/O error. The task completes when it failed.</summary>
		public Task FailNextInvokeWrite()
		{
			var fails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			Volatile.Write(ref _fails, fails);

			return fails.Task;
		}

		/// <summary>The next write waits for <paramref name="until" />. The task completes when the write has started.</summary>
		public Task HoldNextInvokeWrite(Task until)
		{
			var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			_held = (started, until);

			return started.Task;
		}

		private sealed class InvokeStorage(InvokeWriteFails owner, ITransactionalStorage inner) : ITransactionalStorage
		{
		#region Interface IAsyncDisposable

			public ValueTask DisposeAsync() => inner.DisposeAsync();

		#endregion

		#region Interface IDisposable

			public void Dispose() => inner.Dispose();

		#endregion

		#region Interface IStorage

			public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => inner.Get(key);

			public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => inner.Set(key, value);

			public void Remove(ReadOnlySpan<byte> key) => inner.Remove(key);

			public void RemoveAll(ReadOnlySpan<byte> prefix) => inner.RemoveAll(prefix);

		#endregion

		#region Interface ITransactionalStorage

			public async ValueTask CheckPoint(int level)
			{
				if (Interlocked.Exchange(ref owner._fails, value: null) is { } fails)
				{
					fails.SetResult();

					throw new IOException("Transient storage failure.");
				}

				if (owner._held is { } held)
				{
					owner._held = null;
					held.Started.SetResult();

					await held.Until;
				}

				await inner.CheckPoint(level);
			}

			public ValueTask Shrink() => inner.Shrink();

		#endregion
		}
	}
}
