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
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     One invoke of a resumed state machine that cannot be started again does not fail the resume of the others: the
///     failure is that of the invoke. <see cref="PersistedExternalServiceScopeManager" /> handles so a failed start, but
///     not a failure to make what the invoke is started from.
/// </summary>
[TestClass]
public class PersistedExternalServiceScopeManagerResumeFactoryDefectTest
{
	[TestMethod]
	[Timeout(30000)]
	public async Task KeptInvokeWhoseServiceClassCannotBeMade_DoesNotFailTheResumeOfTheOtherInvoke()
	{
		await using var storage = new TestTransactionalStorage();
		var broken = CreateInvokeData("broken");
		var healthy = CreateInvokeData("healthy");

		var suspendedService = new Mock<IExternalService>();
		suspendedService.Setup(static service => service.GetResult()).Returns(ValueTask.FromException<DataModelValue>(new ExternalServiceSuspendedException { Owner = new object() }));
		var firstMonitor = new CapturingTaskMonitor();

		await using (var firstManager = await CreateScopeManager(storage, suspendedService.Object, firstMonitor, static _ => { }))
		{
			await firstManager.Start(CreateExternalServiceClass(broken), CancellationToken.None);
			await firstManager.Start(CreateExternalServiceClass(healthy), CancellationToken.None);
			await Task.WhenAll(firstMonitor.ForgottenTasks);
		}

		var running = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var resumedService = new Mock<IExternalService>();
		resumedService.As<IResumableExternalService>();
		resumedService.Setup(static service => service.GetResult()).Returns(new ValueTask<DataModelValue>(running.Task));
		var started = new List<InvokeId>();

		await using var resumedManager = await CreateScopeManager(
			storage, resumedService.Object, new CapturingTaskMonitor(), invokeData =>
																		{
																			if (invokeData.InvokeId == broken.InvokeId)
																			{
																				throw new InvalidOperationException("The service class cannot be made.");
																			}

																			started.Add(invokeData.InvokeId);
																		});

		await resumedManager.InitializeAsync();

		CollectionAssert.AreEqual(new[] { healthy.InvokeId }, started);
		resumedService.Verify(static service => service.GetResult(), Times.Once);

		running.SetResult(DataModelValue.Undefined);
	}

	private static InvokeData CreateInvokeData(string id) =>
		new(
			InvokeId.FromString(id, "unique-" + id),
			new FullUri("urn:service"),
			Source: null,
			RawContent: null,
			Content: default,
			Parameters: default);

	private static async ValueTask<PersistedExternalServiceScopeManager> CreateScopeManager(ITransactionalStorage storage,
																							IExternalService externalService,
																							ITaskMonitor taskMonitor,
																							Action<InvokeData> onResume)
	{
		var converter = new DataConverter(caseSensitivity: null);
		var services = new ServiceCollection();
		services.AddConstant(externalService);
		services.AddConstant(converter);
		services.AddConstant(Mock.Of<IExternalCommunication>(value => value.TrySend(It.IsAny<IOutgoingEvent>()) == new ValueTask<SendStatus>(SendStatus.Sent)));
		services.AddConstant(Mock.Of<ISuspendSignal>());
		services.AddConstant(Mock.Of<ILogger<ExternalServiceController>>());
		services.AddConstant(Mock.Of<ILogger<PersistedExternalServiceController>>());
		services.AddSharedImplementation<PersistedExternalServiceController>(SharedWithin.Scope).For<IExternalServiceController>();

		var provider = services.BuildProvider();

		return new PersistedExternalServiceScopeManager
			   {
				   LoggerBase = Mock.Of<ILogger<ExternalServiceScopeManager>>(),
				   Storage = storage,
				   Logger = Mock.Of<ILogger<PersistedExternalServiceScopeManager>>(),
				   ResumeExternalServiceClassFactory = invokeData =>
													   {
														   onResume(invokeData);

														   return new ValueTask<ResumeExternalServiceClass>(CreateResumeExternalServiceClass(invokeData));
													   },
				   ServiceScopeFactory = await provider.GetRequiredService<IServiceScopeFactory>(),
				   ExternalServiceCollection = new ExternalServiceCollection
											   {
												   DeadLetterQueue = Mock.Of<IDeadLetterQueue<IExternalServiceCollection>>(),
												   ExternalServiceGlobalCollection = Mock.Of<IExternalServiceGlobalCollection>()
											   },
				   TaskMonitor = taskMonitor,
				   DisposeToken = new DisposeToken(),
				   EventDispatcher = Mock.Of<IEventDispatcher>(),
				   DataConverter = converter
			   };
	}

	private static ExternalServiceClass CreateExternalServiceClass(InvokeData invokeData) =>
		new(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(service => service.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>());

	private static ResumeExternalServiceClass CreateResumeExternalServiceClass(InvokeData invokeData) =>
		new(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(service => service.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>());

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

	/// <summary>A storage that outlives the scope managers opened over it.</summary>
	private sealed class TestTransactionalStorage : ITransactionalStorage
	{
		private readonly InMemoryStorage _storage = new(writeOnly: false);

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync()
		{
			Dispose();

			return ValueTask.CompletedTask;
		}

	#endregion

	#region Interface IDisposable

		public void Dispose() => _storage.Dispose();

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => _storage.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _storage.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => _storage.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => _storage.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public ValueTask CheckPoint(int level) => ValueTask.CompletedTask;

		public ValueTask Shrink() => ValueTask.CompletedTask;

	#endregion
	}
}
