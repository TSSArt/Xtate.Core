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
///     As <see cref="ContextCheckPointFailureDefectTest" />, for a host that keeps state machines in memory on
///     demand.
/// </summary>
[TestClass]
public class OnDemandCheckPointFailureDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <transition event="go"><log label="go" /></transition>
								     </state>
								   </scxml>
								   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ContextCheckPointFails_WhatTheRootKeepsStays()
	{
		var sessionId = SessionId.FromString("on-demand-checkpoint-failure");
		var storage = new FailingMachineStorage(new CrashStorage());
		var labels = new Labels();
		var states = new PersistedTestHost.InterpreterStates();

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(
			services =>
			{
				services.AddConstant<IStorageProvider>(storage);
				services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
				services.AddConstant<ILogController>(labels);
				services.AddConstant(states);
				services.AddImplementation<PersistedTestHost.StateWitness>().For<INotifyStateChanged>();
			});

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		// The machine handles an event only after its first stable state is written.
		await Send();
		await labels.WaitFor(label: "go", count: 1);
		await states.WaitForWaiting(1);

		labels.Hold("go");
		await Send();
		await labels.WaitFor(label: "go", count: 2);
		storage.FailNextContextCheckPoint();
		labels.Release();

		await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await started.GetResult());

		Assert.IsTrue((await storage.Copy()).ContainsPartition("sm-" + sessionId), message: "The storage of the root is removed.");

		ValueTask Send() => dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("go")) { Type = EventType.External }, CancellationToken.None);
	}

	/// <summary>
	///     The directory names the tree again before the host knows that its previous stay is over: the same host takes it.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task ContextCheckPointFails_TheHostResumesTheMachineByItselfAndTheEventIsHandled()
	{
		var sessionId = SessionId.FromString("on-demand-checkpoint-failure-resumed");
		var storage = new FailingMachineStorage(new CrashStorage());
		var labels = new Labels();
		var states = new PersistedTestHost.InterpreterStates();
		var connection = new InMemoryMachineRepository(TimeProvider.System).Connect();

		await using var container = CreateContainer(storage, labels, states, new LateAnswer(connection), connection);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var started = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		await Send();
		await labels.WaitFor(label: "go", count: 1);
		await states.WaitForWaiting(1);

		labels.Hold("go");
		await Send();
		await labels.WaitFor(label: "go", count: 2);
		storage.FailNextContextCheckPoint();
		labels.Release();
		await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await started.GetResult());

		// The check point after the second event was not written: the resumed machine handles that event again.
		await labels.WaitFor(label: "go", count: 3);

		await host.Suspend();

		ValueTask Send() => dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("go")) { Type = EventType.External }, CancellationToken.None);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task CheckPointOfAParentFails_TheMachineItInvokedGoesOnAfterTheResume()
	{
		var sessionId = SessionId.FromString("on-demand-checkpoint-failure-parent");
		var storage = new FailingMachineStorage(new CrashStorage());
		var labels = new Labels();
		var states = new PersistedTestHost.InterpreterStates();
		var connection = new InMemoryMachineRepository(TimeProvider.System).Connect();

		await using var container = CreateContainer(storage, labels, states, new LateAnswer(connection), connection);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var started = await scopeManager.Start(new ScxmlStringStateMachine(ContextCheckPointFailureDefectTest.ParentWithChild) { SessionId = sessionId }, SecurityContext.Standard);

		await Send("go");
		await labels.WaitFor(label: "child-first", count: 1);
		await states.WaitForWaiting(2);

		labels.Hold("touch");
		await Send("touch");
		await labels.WaitFor(label: "touch", count: 1);
		storage.FailNextContextCheckPointOf(sessionId);
		labels.Release();
		await Assert.ThrowsExactlyAsync<CheckPointFailedException>(async () => await started.GetResult());

		// The parent is resumed and handles the event again.
		await labels.WaitFor(label: "touch", count: 2);
		await Send("go");
		await labels.WaitForAny("child-second", "error");

		Assert.AreEqual(expected: "child-first, touch, touch, child-second", labels.ToString());

		await host.Suspend();

		ValueTask Send(string name) => dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
	}

	/// <summary>The host took the tree again, and is stopped before the previous stay of the tree is over.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStopsWhileATreeWaitsForItsPreviousStay_TheTreeIsNotResumed()
	{
		var sessionId = SessionId.FromString("on-demand-checkpoint-failure-stopped");
		var storage = new FailingMachineStorage(new CrashStorage());
		var labels = new Labels();
		var states = new PersistedTestHost.InterpreterStates();
		var connection = new InMemoryMachineRepository(TimeProvider.System).Connect();
		var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var directory = new LateAnswer(connection) { Released = released.Task };

		await using var container = CreateContainer(storage, labels, states, directory, connection);

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		await Send();
		await labels.WaitFor(label: "go", count: 1);
		await states.WaitForWaiting(1);

		labels.Hold("go");
		await Send();
		await labels.WaitFor(label: "go", count: 2);
		storage.FailNextContextCheckPoint();
		labels.Release();
		await directory.Tried;

		var stop = host.Stop().AsTask();

		await directory.ReadStopped;
		released.SetResult();
		await stop;

		// The resume that waited has come to its end when the host is suspended: a tree it brought back would be in memory.
		await host.Suspend();

		Assert.AreEqual(expected: 2, labels.Count("go"));
		Assert.AreEqual(expected: 1, directory.Claims);

		ValueTask Send() => dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("go")) { Type = EventType.External }, CancellationToken.None);
	}

	private static Container CreateContainer(IStorageProvider storage,
											 Labels labels,
											 PersistedTestHost.InterpreterStates states,
											 IStateMachineDirectory directory,
											 ISuspendedEventScheduler scheduler) =>
		Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																				 {
																					 services.AddConstant(storage);
																					 services.AddConstant(
																						 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																					 services.AddConstant<ILogController>(labels);
																					 services.AddConstant(states);
																					 services.AddImplementation<PersistedTestHost.StateWitness>().For<INotifyStateChanged>();
																					 services.AddConstant(directory);
																					 services.AddConstant(scheduler);
																				 });

	/// <summary>Answers that a tree is suspended only when the host was given the tree again and tried to resume it.</summary>
	private sealed class LateAnswer(IStateMachineDirectory directory) : IStateMachineDirectory
	{
		private readonly TaskCompletionSource _readStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _tried = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private int _claims;

		/// <summary>The host was given the tree again and tried to resume it.</summary>
		public Task Tried => _tried.Task;

		/// <summary>The host takes no tree any more.</summary>
		public Task ReadStopped => _readStopped.Task;

		/// <summary>How many times a tree was claimed.</summary>
		public int Claims => Volatile.Read(ref _claims);

		/// <summary>What the answer waits for besides.</summary>
		public Task Released { get; init; } = Task.CompletedTask;

	#region Interface IStateMachineDirectory

		public IAsyncEnumerable<SessionId> ReadLostTrees() => directory.ReadLostTrees();

		public IAsyncEnumerable<SessionId> ReadUnfinishedTrees() => Read();

		public ValueTask<bool> Claim(SessionId rootSessionId, SessionId sessionId)
		{
			Interlocked.Increment(ref _claims);

			return directory.Claim(rootSessionId, sessionId);
		}

		public ValueTask<SessionId?> FindRoot(SessionId sessionId) => directory.FindRoot(sessionId);

		public ValueTask MachineEnded(SessionId sessionId) => directory.MachineEnded(sessionId);

		public ValueTask ResumeFailed(SessionId rootSessionId, bool nothingKept) => directory.ResumeFailed(rootSessionId, nothingKept);

		public async ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle)
		{
			await directory.TreeSuspended(rootSessionId, sessionIds, idle);

			await _tried.Task;
			await Released;
		}

	#endregion

		private async IAsyncEnumerable<SessionId> Read([EnumeratorCancellation] CancellationToken token = default)
		{
			try
			{
				await foreach (var rootSessionId in directory.ReadUnfinishedTrees().WithCancellation(token))
				{
					yield return rootSessionId;

					// The host asks for the next tree after it began to resume this one.
					_tried.TrySetResult();
				}
			}
			finally
			{
				_readStopped.TrySetResult();
			}
		}
	}
}
