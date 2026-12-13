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

// ReSharper disable MethodHasAsyncOverload

using System.Threading;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class ExternalServiceScopeManagerCoverageTest
{
	private const int EndedEventId = 14503;

	[TestMethod]
	public async Task DuplicateInvokeIdIsRejectedWithoutCancellingTheOriginalService()
	{
		var id = InvokeId.FromString("duplicate");
		var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var controller = new Mock<IExternalServiceController>();
		controller.Setup(value => value.WaitForCompletion()).Returns(new ValueTask(completion.Task));
		var collection = new Mock<IExternalServiceCollection>();
		var monitor = new CapturingTaskMonitor();
		await using var manager = await CreateManager(controller.Object, collection.Object, monitor);
		await manager.Start(CreateExternalServiceClass(CreateInvokeData(id)), CancellationToken.None);
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
																	   await manager.Start(CreateExternalServiceClass(CreateInvokeData(id)), CancellationToken.None));
		Assert.IsFalse(monitor.ForgottenTasks.Single().IsCompleted);
		collection.Verify(value => value.Unregister(id), Times.Never);
		completion.SetResult();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await monitor.ForgottenTasks.Single().WaitAsync(timeout.Token);
		collection.Verify(value => value.Unregister(id), Times.Once);
	}

	[TestMethod]
	public async Task EndOfTheInvokeIsRecordedOnceWithItsIdAndItsType()
	{
		var controller = new Mock<IExternalServiceController>();
		controller.Setup(static value => value.WaitForCompletion()).Returns(default(ValueTask));
		var log = new RecordingLog();
		var monitor = new CapturingTaskMonitor();
		await using var manager = await CreateManager(controller.Object, Mock.Of<IExternalServiceCollection>(), monitor, logger: log.CreateLogger<ExternalServiceScopeManager>());

		await manager.Start(CreateExternalServiceClass(CreateInvokeData(InvokeId.FromString("ended-invoke"))), CancellationToken.None);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await monitor.ForgottenTasks.Single().WaitAsync(timeout.Token);

		var entry = log.Single(EndedEventId);

		Assert.AreEqual(Xtate.Logging.Level.Debug, entry.Level);
		Assert.StartsWith("Invoke ended. InvokeId: [ended-invoke], ServiceType: [", entry.Message!);
	}

	[TestMethod]
	public async Task StartRegistersServiceWaitsForControllerAndCleansUpAfterCompletion()
	{
		var invokeId = InvokeId.FromString("invoke");
		var controllerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var controller = new Mock<IExternalServiceController>();
		controller.Setup(static c => c.WaitForCompletion()).Returns(new ValueTask(controllerCompletion.Task));
		var collection = new Mock<IExternalServiceCollection>();
		var monitor = new CapturingTaskMonitor();
		var manager = await CreateManager(controller.Object, collection.Object, monitor);

		await manager.Start(CreateExternalServiceClass(CreateInvokeData(invokeId)), CancellationToken.None);

		collection.Verify(c => c.Register(invokeId), Times.Once);
		collection.Verify(c => c.SetController(invokeId, controller.Object), Times.Once);
		Assert.HasCount(expected: 1, monitor.ForgottenTasks);
		Assert.IsFalse(monitor.ForgottenTasks[0].IsCompleted);

		controllerCompletion.SetResult();
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await monitor.ForgottenTasks[0].WaitAsync(cts.Token);
		collection.Verify(c => c.Unregister(invokeId), Times.Once);
		await manager.Cancel(invokeId, reason: null, CancellationToken.None);
		await manager.DisposeAsync();
	}

	[TestMethod]
	public async Task CancelDisposesActiveScopeAndCompletionStillUnregistersService()
	{
		var invokeId = InvokeId.FromString("invoke");
		var controllerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var controller = new Mock<IExternalServiceController>();
		controller.Setup(static c => c.WaitForCompletion()).Returns(new ValueTask(controllerCompletion.Task));
		var collection = new Mock<IExternalServiceCollection>();
		var monitor = new CapturingTaskMonitor();
		var manager = await CreateManager(controller.Object, collection.Object, monitor);

		await manager.Start(CreateExternalServiceClass(CreateInvokeData(invokeId)), CancellationToken.None);
		await manager.Cancel(invokeId, reason: null, CancellationToken.None);
		await manager.Cancel(invokeId, reason: null, CancellationToken.None);
		controllerCompletion.SetResult();
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await monitor.ForgottenTasks.Single().WaitAsync(cts.Token);

		collection.Verify(c => c.Unregister(invokeId), Times.Once);
		manager.Dispose();
	}

	[TestMethod]
	public async Task CancelDestroysTheServiceWithTheReason()
	{
		var invokeId = InvokeId.FromString("invoke");
		var controller = new Mock<IExternalServiceController>();
		controller.Setup(static c => c.WaitForCompletion()).Returns(new ValueTask(new TaskCompletionSource().Task));
		var service = new Mock<IExternalService>();
		var manager = await CreateManager(controller.Object, Mock.Of<IExternalServiceCollection>(), new CapturingTaskMonitor(), service.Object);
		await manager.Start(CreateExternalServiceClass(CreateInvokeData(invokeId)), CancellationToken.None);
		var reason = new InvalidOperationException("the invoking machine is destroyed");

		await manager.Cancel(invokeId, reason, CancellationToken.None);

		service.Verify(s => s.Destroy(reason), Times.Once);
		manager.Dispose();
	}

	[TestMethod]
	public async Task FailedControllerResolutionRunsCleanupAndDoesNotLeaveScope()
	{
		var invokeId = InvokeId.FromString("invoke");
		var collection = new Mock<IExternalServiceCollection>();
		var services = new ServiceCollection();
		var provider = services.BuildProvider();
		var manager = new ExternalServiceScopeManager
					  { LoggerBase = Moq.Mock.Of<Xtate.Logging.ILogger<ExternalServiceScopeManager>>(),
						  ServiceScopeFactory = await provider.GetRequiredService<IServiceScopeFactory>(),
						  ExternalServiceCollection = collection.Object,
						  TaskMonitor = new CapturingTaskMonitor()
					  };

		await Assert.ThrowsExactlyAsync<MissedServiceException>([ExcludeFromCodeCoverage] async () =>
																	await manager.Start(CreateExternalServiceClass(CreateInvokeData(invokeId)), CancellationToken.None));

		collection.Verify(c => c.Unregister(invokeId), Times.Once);
		manager.Dispose();
	}

	[TestMethod]
	public async Task DisposedManagerRejectsNewScopesInBothDisposalModes()
	{
		var controller = Mock.Of<IExternalServiceController>();
		var collection = new Mock<IExternalServiceCollection>();
		var syncManager = await CreateManager(controller, collection.Object, new CapturingTaskMonitor());
		syncManager.Dispose();
		syncManager.Dispose();
		CollectionAssert.AreEqual(new[] { true, true }, syncManager.DisposeArguments);

		await Assert.ThrowsExactlyAsync<ObjectDisposedException>([ExcludeFromCodeCoverage] async () =>
																	 await syncManager.Start(CreateExternalServiceClass(CreateInvokeData(InvokeId.FromString("sync"))), CancellationToken.None));

		var asyncManager = await CreateManager(controller, collection.Object, new CapturingTaskMonitor());
		await asyncManager.DisposeAsync();
		await asyncManager.DisposeAsync();
		Assert.AreEqual(expected: 2, asyncManager.DisposeAsyncCoreCount);
		CollectionAssert.AreEqual(new[] { false, false }, asyncManager.DisposeArguments);
		await Assert.ThrowsExactlyAsync<ObjectDisposedException>([ExcludeFromCodeCoverage] async () =>
																	 await asyncManager.Start(CreateExternalServiceClass(CreateInvokeData(InvokeId.FromString("async"))), CancellationToken.None));
	}

	private static async ValueTask<TestExternalServiceScopeManager> CreateManager(IExternalServiceController controller,
																				  IExternalServiceCollection collection,
																				  ITaskMonitor taskMonitor,
																				  IExternalService? service = null,
																				  Xtate.Logging.ILogger<ExternalServiceScopeManager>? logger = null)
	{
		var services = new ServiceCollection();
		services.AddConstant(controller);
		services.AddConstant(service ?? Mock.Of<IExternalService>());
		var provider = services.BuildProvider();

		return new TestExternalServiceScopeManager
			   { LoggerBase = logger ?? Moq.Mock.Of<Xtate.Logging.ILogger<ExternalServiceScopeManager>>(),
				   ServiceScopeFactory = await provider.GetRequiredService<IServiceScopeFactory>(),
				   ExternalServiceCollection = collection,
				   TaskMonitor = taskMonitor
			   };
	}

	private static ExternalServiceClass CreateExternalServiceClass(InvokeData invokeData) =>
		new(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(s => s.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>());

	private static InvokeData CreateInvokeData(InvokeId invokeId) => new(invokeId, new FullUri("urn:service"), Source: null, RawContent: null, DataModelValue.Undefined, DataModelValue.Undefined);

	private sealed class TestExternalServiceScopeManager : ExternalServiceScopeManager
	{
		public List<bool> DisposeArguments { get; } = [];

		public int DisposeAsyncCoreCount { get; private set; }

		protected override void Dispose(bool disposing)
		{
			DisposeArguments.Add(disposing);

			base.Dispose(disposing);
		}

		protected override async ValueTask DisposeAsyncCore()
		{
			DisposeAsyncCoreCount++;

			await base.DisposeAsyncCore();
		}
	}

	[ExcludeFromCodeCoverage]
	private sealed class CapturingTaskMonitor : ITaskMonitor
	{
		public List<Task> ForgottenTasks { get; } = [];

	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task.WaitAsync(token);

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task.WaitAsync(token);

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => new(valueTask.AsTask().WaitAsync(token));

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => new(valueTask.AsTask().WaitAsync(token));

		public void Forget(Task task, string? operation) => ForgottenTasks.Add(task);

		public void Forget(ValueTask valueTask, string? operation) => ForgottenTasks.Add(valueTask.AsTask());

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) => ForgottenTasks.Add(valueTask.AsTask());

	#endregion
	}
}
