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

using System.Threading;
using Xtate.Class;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Interpreter.Services;
using Xtate.IoC;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class QueueAndScopeLifecycleTest
{
	[TestMethod]
	[Timeout(30000)]
	public async Task CancelledDispatch_DoesNotWakeAReaderAndCompletionReleasesIt()
	{
		using var queue = new EventQueue();
		var waiting = queue.WaitToEvent().AsTask();

		await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () =>
																   await queue.Dispatch(new IncomingEvent { Name = EventName.FromString("cancelled") }, new CancellationToken(canceled: true)));

		Assert.IsFalse(waiting.IsCompleted);
		queue.Complete();
		Assert.IsFalse(await waiting);
		Assert.IsFalse(queue.TryReadEvent(out _));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task CancelledDispatchBetweenAcceptedEventsPreservesTheirOrderOnCompletion()
	{
		using var queue = new EventQueue();
		var first = new IncomingEvent { Name = EventName.FromString("first") };
		var last = new IncomingEvent { Name = EventName.FromString("last") };
		await queue.Dispatch(first, CancellationToken.None);
		await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () =>
																   await queue.Dispatch(new IncomingEvent { Name = EventName.FromString("cancelled") }, new CancellationToken(canceled: true)));
		await queue.Dispatch(last, CancellationToken.None);
		queue.Complete();

		Assert.IsTrue(queue.TryReadEvent(out var receivedFirst));
		Assert.AreSame(first, receivedFirst);
		Assert.IsTrue(queue.TryReadEvent(out var receivedLast));
		Assert.AreSame(last, receivedLast);
		Assert.IsFalse(await queue.WaitToEvent());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task CancellationAfterDispatch_ThePendingReaderReceivesTheAcceptedEventOnce()
	{
		using var queue = new EventQueue();
		using var cancellation = new CancellationTokenSource();
		var waiting = queue.WaitToEvent().AsTask();
		var accepted = new IncomingEvent { Name = EventName.FromString("accepted") };

		await queue.Dispatch(accepted, cancellation.Token);
		await cancellation.CancelAsync();
		queue.Complete();

		Assert.IsTrue(await waiting);
		Assert.IsTrue(queue.TryReadEvent(out var received));
		Assert.AreSame(accepted, received);
		Assert.IsFalse(await queue.WaitToEvent());
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	[Timeout(30000)]
	public async Task CancelledOrCompletedController_ReleasesWaitersAndIsDisposedOnce(bool cancelled)
	{
		var completion = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var controller = new Mock<IStateMachineController>();
		var resource = controller.As<IDisposable>();
		controller.Setup(static value => value.GetResult()).Returns(new ValueTask<DataModelValue>(completion.Task));
		await using var container = Container.Create(services => services.AddShared<IStateMachineController>(SharedWithin.Scope, _ => controller.Object));
		await using var manager = new StateMachineScopeManager
								  {
									  HostXIncludeOptions = null,
									  HostUnhandledErrorBehaviour = null,
									  LoggerBase = Mock.Of<ILogger<StateMachineScopeManager>>(),
									  DisposeToken = new DisposeToken(),
									  ServiceScopeFactory = await container.GetRequiredService<IServiceScopeFactory>(),
									  StateMachineCollection = new StateMachineCollection(),
									  TaskMonitor = Mock.Of<ITaskMonitor>()
								  };

		var machine = new RuntimeStateMachine(Mock.Of<IStateMachine>()) { SessionId = SessionId.FromString("lifecycle") };
		var running = await manager.Start(machine, SecurityContext.Standard);
		var result = running.GetResult().AsTask();
		var waiting = ((IStateMachineScopeManager)manager).WaitAll().AsTask();
		Assert.IsFalse(waiting.IsCompleted);

		if (cancelled)
		{
			completion.SetCanceled();
			await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
			await Assert.ThrowsAsync<OperationCanceledException>(() => result);
		}
		else
		{
			completion.SetResult(new DataModelValue("completed"));
			await waiting;
			Assert.AreEqual(expected: "completed", (await result).AsString());
		}

		await manager.Destroy(machine.SessionId);
		resource.Verify(static value => value.Dispose(), Times.Once);
	}

	/// <summary>The session is free already, and what the state machine kept is still being removed.</summary>
	[TestMethod]
	[Timeout(30000)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task WaitAllAndDestroyAll_WaitForTheCleanupOfAStateMachineThatLeftTheMemory(bool destroy)
	{
		var controller = Mock.Of<IStateMachineController>(value => value.GetResult() == new ValueTask<DataModelValue>(new DataModelValue("completed")));
		await using var container = Container.Create(services => services.AddShared<IStateMachineController>(SharedWithin.Scope, _ => controller));
		await using var manager = new SlowCleanup
								  {
									  HostXIncludeOptions = null,
									  HostUnhandledErrorBehaviour = null,
									  LoggerBase = Mock.Of<ILogger<StateMachineScopeManager>>(),
									  DisposeToken = new DisposeToken(),
									  ServiceScopeFactory = await container.GetRequiredService<IServiceScopeFactory>(),
									  StateMachineCollection = new StateMachineCollection(),
									  TaskMonitor = Mock.Of<ITaskMonitor>()
								  };

		await manager.Start(new RuntimeStateMachine(Mock.Of<IStateMachine>()) { SessionId = SessionId.FromString("slow-cleanup") }, SecurityContext.Standard);
		await manager.Left.Task;

		var waiting = (destroy ? manager.DestroyAll() : manager.WaitAll()).AsTask();

		Assert.IsFalse(waiting.IsCompleted);

		manager.Removed.SetResult();
		await waiting;
	}

	private sealed class SlowCleanup : StateMachineScopeManager
	{
		/// <summary>Completes when the state machine is not in memory any more.</summary>
		public TaskCompletionSource Left { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource Removed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		protected override async ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted)
		{
			await base.Cleanup(stateMachineClass, exception, isStarted);

			Left.SetResult();
			await Removed.Task;
		}
	}
}
