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

using System.Globalization;
using System.Threading;
using System.Threading.Channels;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class PersistedExternalServiceScopeManagerCoverageTest
{
	private const int StartFailedEventId = 15901;

	private const int EndNotWrittenEventId = 15902;

	[TestMethod]
	public async Task PersistenceModuleReplacesExternalServiceLifecycleServicesAndRegistersResumeClass()
	{
		var source = Mock.Of<IExternalServiceSource>();
		var parameters = Mock.Of<IExternalServiceParameters>();
		var invokeId = Mock.Of<IExternalServiceInvokeId>(value => value.InvokeId == InvokeId.FromString("invoke", "unique-invoke"));
		var type = Mock.Of<IExternalServiceType>(value => value.Type == Const.ScxmlServiceTypeId);
		var location = Mock.Of<IStateMachineLocation>();
		var sessionId = Mock.Of<IStateMachineSessionId>(value => value.SessionId == SessionId.FromString("parent"));
		var stateMachine = Mock.Of<IStateMachine>();
		await using var container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																									 {
																										 services.AddConstant(source);
																										 services.AddConstant(parameters);
																										 services.AddConstant(invokeId);
																										 services.AddConstant(type);
																										 services.AddConstant(location);
																										 services.AddConstant(sessionId);
																										 services.AddConstant(stateMachine);
																										 services.AddConstant(
																											 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel ==
																												 PersistenceLevel.StableState));
																									 });

		// The machine that invokes is in memory.
		await (await container.GetRequiredService<StateMachineTreeCollection>()).Enter(sessionId.SessionId);

		var dispatcher = await container.GetRequiredService<IExternalServiceCollection>();
		var scopeManager = await container.GetRequiredService<IExternalServiceScopeManager>();
		var controller = await container.GetRequiredService<IExternalServiceController>();
		_ = await container.GetRequiredService<StateMachineExternalService>();
		var resumeClass = await container.GetRequiredService<ResumeExternalServiceClass, InvokeData>(CreateInvokeData());

		Assert.IsInstanceOfType<ExternalServiceCollection>(dispatcher);
		Assert.IsInstanceOfType<PersistedExternalServiceScopeManager>(scopeManager);
		Assert.IsInstanceOfType<PersistedExternalServiceController>(controller);
		Assert.IsNotNull(resumeClass);
	}

	[TestMethod]
	public async Task ResumedStateMachineServiceExecutesRestoredChildAndWaitsForItsCompletion()
	{
		var childSessionId = SessionId.FromString("unique-child");
		var childResult = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		StateMachineClass? resumedChild = null;
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(manager => manager.Execute(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
					.Callback<StateMachineClass, SecurityContext>((stateMachineClass, _) => resumedChild = stateMachineClass)
					.Returns(new ValueTask<DataModelValue>(childResult.Task));
		var stateMachineDispatcher = new Mock<IStateMachineDispatcher>();
		var taskMonitor = new CapturingTaskMonitor();
		var invokeId = InvokeId.FromString(invokeId: "child", uniqueInvokeId: "unique-child");
		var service = new PersistedStateMachineExternalService
					  {
						  ParentPersistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState),
						  LoggerBase = Mock.Of<ILogger<StateMachineExternalService>>(),
						  StateMachineScopeManager = () => new ValueTask<IStateMachineScopeManager>(scopeManager.Object),
						  Logger = Mock.Of<ILogger<PersistedStateMachineExternalService>>(),
						  StateMachineLocation = Mock.Of<IStateMachineLocation>(),
						  StateMachineDispatcher = stateMachineDispatcher.Object,
						  ParentStateMachineSessionId = Mock.Of<IStateMachineSessionId>(value => value.SessionId == SessionId.FromString("parent")),
						  ParentStateMachineHostData = Mock.Of<IStateMachineHostData>(),
						  ParentStateMachineInvokeData = Mock.Of<IStateMachineInvokeData>(),
						  ParentStateMachineRuntimeData = Mock.Of<IStateMachineRuntimeData>(),
						  ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(value => value.InvokeId == invokeId),
						  ExternalServiceType = Mock.Of<IExternalServiceType>(value => value.Type == Const.ScxmlServiceTypeId),
						  TaskMonitor = taskMonitor,
						  SecurityContext = SecurityContext.Standard,
						  SuspendSignal = Mock.Of<ISuspendSignal>(),
						  ExternalServiceSourceBase = Mock.Of<IExternalServiceSource>(value => value.Content == DataModelValue.Undefined),
						  ExternalServiceParametersBase = Mock.Of<IExternalServiceParameters>(value => value.Parameters == DataModelValue.Undefined),
						  TaskMonitorBase = taskMonitor,
						  DisposeTokenBase = new DisposeToken(CancellationToken.None)
					  };

		await ((IResumableExternalService)service).RestoreExecutionState();
		var completion = ((IExternalService)service).GetResult();
		Assert.IsFalse(completion.IsCompleted);
		var invokedStateMachine = Assert.IsInstanceOfType<ResumedInvokedStateMachine>(resumedChild);
		Assert.AreEqual(childSessionId.Value, invokedStateMachine.SessionId.Value);
		Assert.AreEqual(SessionId.FromString("parent"), invokedStateMachine.ParentSessionId);
		Assert.AreEqual(invokeId, invokedStateMachine.InvokeId);
		Assert.AreEqual(Const.ScxmlServiceTypeId, invokedStateMachine.Type);

		childResult.SetResult(new DataModelValue("child-result"));
		Assert.AreEqual(expected: "child-result", (await completion).AsString());

		await service.DisposeAsync();
		stateMachineDispatcher.Verify(dispatcher => dispatcher.Destroy(childSessionId, null), Times.Once);
	}

	[TestMethod]
	public async Task ResumedStateMachineServiceWaitsForChildFailureAndPropagatesIt()
	{
		var childFailure = new InvalidOperationException("resumed child failed");
		var childResult = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(manager => manager.Execute(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
					.Returns(new ValueTask<DataModelValue>(childResult.Task));
		var stateMachineDispatcher = new Mock<IStateMachineDispatcher>();
		var taskMonitor = new CapturingTaskMonitor();
		var invokeId = InvokeId.FromString(invokeId: "failing-child", uniqueInvokeId: "unique-failing-child");
		var service = new PersistedStateMachineExternalService
					  {
						  ParentPersistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState),
						  LoggerBase = Mock.Of<ILogger<StateMachineExternalService>>(),
						  StateMachineScopeManager = () => new ValueTask<IStateMachineScopeManager>(scopeManager.Object),
						  Logger = Mock.Of<ILogger<PersistedStateMachineExternalService>>(),
						  StateMachineLocation = Mock.Of<IStateMachineLocation>(),
						  StateMachineDispatcher = stateMachineDispatcher.Object,
						  ParentStateMachineSessionId = Mock.Of<IStateMachineSessionId>(value => value.SessionId == SessionId.FromString("parent")),
						  ParentStateMachineHostData = Mock.Of<IStateMachineHostData>(),
						  ParentStateMachineInvokeData = Mock.Of<IStateMachineInvokeData>(),
						  ParentStateMachineRuntimeData = Mock.Of<IStateMachineRuntimeData>(),
						  ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(value => value.InvokeId == invokeId),
						  ExternalServiceType = Mock.Of<IExternalServiceType>(value => value.Type == Const.ScxmlServiceTypeId),
						  TaskMonitor = taskMonitor,
						  SecurityContext = SecurityContext.Standard,
						  SuspendSignal = Mock.Of<ISuspendSignal>(),
						  ExternalServiceSourceBase = Mock.Of<IExternalServiceSource>(value => value.Content == DataModelValue.Undefined),
						  ExternalServiceParametersBase = Mock.Of<IExternalServiceParameters>(value => value.Parameters == DataModelValue.Undefined),
						  TaskMonitorBase = taskMonitor,
						  DisposeTokenBase = new DisposeToken(CancellationToken.None)
					  };

		await ((IResumableExternalService)service).RestoreExecutionState();
		var completion = ((IExternalService)service).GetResult();
		Assert.IsFalse(completion.IsCompleted);

		childResult.SetException(childFailure);
		var actualFailure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await completion);
		Assert.AreSame(childFailure, actualFailure);

		await service.DisposeAsync();
		stateMachineDispatcher.Verify(dispatcher => dispatcher.Destroy(It.Is<SessionId>(sessionId => sessionId.Value == invokeId.UniqueId.Value), null), Times.Once);
	}

	[TestMethod]
	public async Task PersistedControllerReportsTerminatedNonResumableService()
	{
		var service = new Mock<IExternalService>(MockBehavior.Strict);
		var sentEvents = new List<IOutgoingEvent>();
		var externalCommunication = new Mock<IExternalCommunication>();
		externalCommunication.Setup(communication => communication.TrySend(It.IsAny<IOutgoingEvent>()))
							 .Returns((IOutgoingEvent outgoingEvent) =>
									  {
										  sentEvents.Add(outgoingEvent);

										  return new ValueTask<SendStatus>(SendStatus.Sent);
									  });
		var invokeId = InvokeId.FromString("invoke");
		var controller = CreateController(service.Object, invokeId, externalCommunication.Object, resume: true);

		await controller.InitializeAsync();
		await controller.WaitForCompletion();

		Assert.AreEqual(EventName.GetErrorInvokeName(invokeId), sentEvents.Single().Name);
		service.VerifyNoOtherCalls();
	}

	/// <summary>An invoked state machine that is not kept is destroyed by a suspend; one that failed at it is worth a warning.</summary>
	[TestMethod]
	[DataRow(DestroyReason.DestroySignal, Level.Debug)]
	[DataRow(DestroyReason.UnhandledError, Level.Warning)]
	public async Task InvokedMachineThatIsDestroyedAtASuspend_IsAWarningOnlyWhenItFailed(DestroyReason reason, Level level)
	{
		var service = new Mock<IExternalService>();
		service.Setup(static item => item.GetResult()).Returns(ValueTask.FromException<DataModelValue>(new StateMachineDestroyedException("ended") { Reason = reason, Owner = new object() }));
		var recorder = new LogRecorder<PersistedExternalServiceController>();
		var controller = CreateController(
			service.Object, InvokeId.FromString("invoke"), Mock.Of<IExternalCommunication>(), suspendSignal: Mock.Of<ISuspendSignal>(static signal => signal.IsSuspendRequested), logger: recorder);

		await controller.InitializeAsync();
		await Assert.ThrowsExactlyAsync<ExternalServiceSuspendedException>(async () => await controller.WaitForCompletion());

		var record = recorder.Records.Single();

		Assert.AreEqual(expected: 15912, record.EventId);
		Assert.AreEqual(level, record.Level);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ActiveInvokeDataIsRestoredAndRemovedInvokesAreNotResumed()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		await using var firstManager = await PersistSuspendedInvoke(storage, invokeData);
		var restoredInvokes = new List<InvokeData>();
		var result = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondService = new Mock<IExternalService>();
		secondService.As<IResumableExternalService>();
		secondService.Setup(static service => service.GetResult()).Returns(new ValueTask<DataModelValue>(result.Task));
		var secondMonitor = new CapturingTaskMonitor();
		await using var secondManager = await CreateScopeManager(storage, CreateCollection(), secondService.Object, secondMonitor, restoredInvokes.Add);

		await secondManager.InitializeAsync();

		var restored = restoredInvokes.Single();
		Assert.AreEqual(invokeData.InvokeId, restored.InvokeId);
		Assert.AreEqual(invokeData.Type, restored.Type);
		Assert.AreEqual(invokeData.Source, restored.Source);
		Assert.AreEqual(invokeData.RawContent, restored.RawContent);
		AssertDataModelListEqual(invokeData.Content, restored.Content);
		AssertDataModelListEqual(invokeData.Parameters, restored.Parameters);

		result.SetResult(DataModelValue.Undefined);
		await Task.WhenAll(secondMonitor.ForgottenTasks);
		await storage.WaitForCheckPoints(2);

		var thirdInvokes = new List<InvokeData>();
		await using var thirdManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), thirdInvokes.Add);
		await thirdManager.InitializeAsync();

		Assert.IsEmpty(thirdInvokes);
		Assert.AreEqual(expected: 3, storage.CheckPointCount);
		Assert.AreEqual(expected: 1, storage.ShrinkCount);
	}

	[TestMethod]
	public async Task CompletedExternalServiceIsNotRestored()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		var firstService = new Mock<IExternalService>();
		firstService.Setup(static service => service.GetResult()).Returns(new ValueTask<DataModelValue>(DataModelValue.Undefined));
		var firstMonitor = new CapturingTaskMonitor();
		await using var firstManager = await CreateScopeManager(storage, CreateCollection(), firstService.Object, firstMonitor);

		var result = await firstManager.Start(CreateExternalServiceClass(invokeData, CreateCollection()), CancellationToken.None);
		await result.WaitForCompletion();
		await Task.WhenAll(firstMonitor.ForgottenTasks);

		var restoredInvokes = new List<InvokeData>();
		await using var secondManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), restoredInvokes.Add);
		await secondManager.InitializeAsync();

		Assert.IsEmpty(restoredInvokes);
	}

	[TestMethod]
	public void PersistedInvokeDataRoundTripsAllFields()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var expected = CreateInvokeData();

		new PersistedInvokeData(expected.InvokeId, expected.Type, expected.Source, expected.RawContent, expected.Content, expected.Parameters).Store(new Bucket(storage));
		var actual = new PersistedInvokeData(new Bucket(storage));

		Assert.AreEqual(expected.InvokeId, actual.InvokeId);
		Assert.AreEqual(expected.Type, actual.Type);
		Assert.AreEqual(expected.Source, actual.Source);
		Assert.AreEqual(expected.RawContent, actual.RawContent);
		AssertDataModelListEqual(expected.Content, actual.Content);
		AssertDataModelListEqual(expected.Parameters, actual.Parameters);
	}

	[TestMethod]
	public async Task ResumeStartsOnlyServicesThatImplementPersistenceResumeContract()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		await using var firstManager = await PersistSuspendedInvoke(storage, invokeData);
		var result = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var externalService = new Mock<IExternalService>();
		externalService.Setup(static service => service.GetResult()).Returns(new ValueTask<DataModelValue>(result.Task));
		var resumableExternalService = externalService.As<IResumableExternalService>();
		resumableExternalService.Setup(static service => service.RestoreExecutionState()).Returns(ValueTask.CompletedTask);
		var taskMonitor = new CapturingTaskMonitor();
		await using var scopeManager = await CreateScopeManager(storage, CreateCollection(), externalService.Object, taskMonitor);

		await scopeManager.InitializeAsync();

		resumableExternalService.Verify(static service => service.RestoreExecutionState(), Times.Once);
		Assert.HasCount(expected: 1, taskMonitor.ForgottenTasks);

		result.SetResult(DataModelValue.Undefined);
		await Task.WhenAll(taskMonitor.ForgottenTasks);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ResumeRemovesPersistedServiceThatDoesNotImplementResumeContract()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		await using var firstManager = await PersistSuspendedInvoke(storage, invokeData);
		var taskMonitor = new CapturingTaskMonitor();
		await using var scopeManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), taskMonitor);

		await scopeManager.InitializeAsync();
		await Task.WhenAll(taskMonitor.ForgottenTasks);
		await storage.WaitForCheckPoints(2);

		var restoredInvokes = new List<InvokeData>();
		await using var restoredManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), restoredInvokes.Add);
		await restoredManager.InitializeAsync();

		Assert.IsEmpty(restoredInvokes);
	}

	[TestMethod]
	public async Task ResumeFailureForNonStateMachineSendsParentErrorAndDestroysService()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		await using var firstManager = await PersistSuspendedInvoke(storage, invokeData);
		var externalService = new Mock<IExternalService>(MockBehavior.Strict);
		var sentEvents = new List<IOutgoingEvent>();
		var externalCommunication = new Mock<IExternalCommunication>();
		externalCommunication.Setup(communication => communication.TrySend(It.IsAny<IOutgoingEvent>()))
							 .Returns((IOutgoingEvent outgoingEvent) =>
									  {
										  sentEvents.Add(outgoingEvent);

										  return new ValueTask<SendStatus>(SendStatus.Sent);
									  });
		var dispatcher = new Mock<IExternalServiceCollection>();
		var taskMonitor = new CapturingTaskMonitor();
		await using var scopeManager = await CreateScopeManager(
			storage,
			dispatcher.Object,
			externalService.Object,
			taskMonitor,
			externalCommunication: externalCommunication.Object);

		await scopeManager.InitializeAsync();
		await Task.WhenAll(taskMonitor.ForgottenTasks);

		Assert.AreEqual(EventName.GetErrorInvokeName(invokeData.InvokeId), sentEvents.Single().Name);
		dispatcher.Verify(value => value.Unregister(invokeData.InvokeId), Times.Once);
		externalService.Verify(static service => service.GetResult(), Times.Never);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task MultipleNonResumableServicesEachSendParentErrorAndAreNotRetried()
	{
		await using var storage = new TestTransactionalStorage();
		var firstInvoke = CreateInvokeData("non-resumable-one");
		var secondInvoke = CreateInvokeData("non-resumable-two");
		var suspendedService = new Mock<IExternalService>();
		suspendedService.Setup(static service => service.GetResult())
						.Returns(ValueTask.FromException<DataModelValue>(new ExternalServiceSuspendedException { Owner = new object() }));
		var firstMonitor = new CapturingTaskMonitor();
		var firstCollection = CreateCollection();
		await using var firstManager = await CreateScopeManager(storage, firstCollection, suspendedService.Object, firstMonitor);
		await firstManager.Start(CreateExternalServiceClass(firstInvoke, firstCollection), CancellationToken.None);
		await firstManager.Start(CreateExternalServiceClass(secondInvoke, firstCollection), CancellationToken.None);
		await Task.WhenAll(firstMonitor.ForgottenTasks);

		var nonResumableService = new Mock<IExternalService>(MockBehavior.Strict);
		var sentEvents = new List<IOutgoingEvent>();
		var communication = new Mock<IExternalCommunication>();
		communication.Setup(value => value.TrySend(It.IsAny<IOutgoingEvent>()))
					 .Returns((IOutgoingEvent outgoingEvent) =>
							  {
								  sentEvents.Add(outgoingEvent);

								  return new ValueTask<SendStatus>(SendStatus.Sent);
							  });
		var resumedCollection = new Mock<IExternalServiceCollection>();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var resumedManager = await CreateScopeManager(
			storage,
			resumedCollection.Object,
			nonResumableService.Object,
			resumedMonitor,
			externalCommunication: communication.Object);

		await resumedManager.InitializeAsync();
		await Task.WhenAll(resumedMonitor.ForgottenTasks);
		await storage.WaitForCheckPoints(4);

		Assert.HasCount(expected: 2, sentEvents);
		CollectionAssert.AreEquivalent(
			new[] { EventName.GetErrorInvokeName(firstInvoke.InvokeId), EventName.GetErrorInvokeName(secondInvoke.InvokeId) },
			sentEvents.Select(outgoingEvent => outgoingEvent.Name).ToArray());
		resumedCollection.Verify(value => value.Unregister(firstInvoke.InvokeId), Times.Once);
		resumedCollection.Verify(value => value.Unregister(secondInvoke.InvokeId), Times.Once);
		nonResumableService.Verify(static service => service.GetResult(), Times.Never);

		var retriedInvokes = new List<InvokeData>();
		await using var thirdManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), retriedInvokes.Add);
		await thirdManager.InitializeAsync();
		Assert.IsEmpty(retriedInvokes);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task RestoreExceptionSendsParentErrorWithoutExecutingServiceAndRemovesPersistedEntry()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData("restore-failure");
		await using var firstManager = await PersistSuspendedInvoke(storage, invokeData);
		var externalService = new Mock<IExternalService>(MockBehavior.Strict);
		var resumableService = externalService.As<IResumableExternalService>();
		resumableService.Setup(static service => service.RestoreExecutionState())
						.Returns(ValueTask.FromException(new InvalidOperationException("restore failed")));
		var sentEvents = new List<IOutgoingEvent>();
		var communication = new Mock<IExternalCommunication>();
		communication.Setup(value => value.TrySend(It.IsAny<IOutgoingEvent>()))
					 .Returns((IOutgoingEvent outgoingEvent) =>
							  {
								  sentEvents.Add(outgoingEvent);

								  return new ValueTask<SendStatus>(SendStatus.Sent);
							  });
		var dispatcher = new Mock<IExternalServiceCollection>();
		var taskMonitor = new CapturingTaskMonitor();
		await using var resumedManager = await CreateScopeManager(
			storage,
			dispatcher.Object,
			externalService.Object,
			taskMonitor,
			externalCommunication: communication.Object);

		await resumedManager.InitializeAsync();
		await Task.WhenAll(taskMonitor.ForgottenTasks);
		await storage.WaitForCheckPoints(2);

		Assert.AreEqual(EventName.GetErrorInvokeName(invokeData.InvokeId), sentEvents.Single().Name);
		resumableService.Verify(static service => service.RestoreExecutionState(), Times.Once);
		externalService.Verify(static service => service.GetResult(), Times.Never);
		dispatcher.Verify(value => value.Unregister(invokeData.InvokeId), Times.Once);

		var retriedInvokes = new List<InvokeData>();
		await using var thirdManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), retriedInvokes.Add);
		await thirdManager.InitializeAsync();
		Assert.IsEmpty(retriedInvokes);
	}

	[TestMethod]
	public async Task ScopeManagerCapturesExternalServiceSuspendedExceptionAndPreservesServiceForResume()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		await using var firstManager = await PersistSuspendedInvoke(storage, invokeData);
		var restoredInvokes = new List<InvokeData>();
		await using var secondManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), restoredInvokes.Add);

		await secondManager.InitializeAsync();

		Assert.AreEqual(invokeData.InvokeId, restoredInvokes.Single().InvokeId);
	}

	[TestMethod]
	public async Task SuspendCancellationPreservesServiceForResumeWithoutSendingParentError()
	{
		var cancellation = new CancellationToken(canceled: true);
		var externalService = new Mock<IExternalService>();
		externalService.Setup(static service => service.GetResult()).Returns(ValueTask.FromCanceled<DataModelValue>(cancellation));
		var suspendSignal = new SuspendSignal();
		suspendSignal.Suspend();
		var externalCommunication = new Mock<IExternalCommunication>();
		var controller = new PersistedExternalServiceController
						 {
							 ExternalService = externalService.Object,
							 DataConverter = new DataConverter(caseSensitivity: null),
							 ExternalCommunication = externalCommunication.Object,
							 LoggerBase = Mock.Of<ILogger<ExternalServiceController>>(),
							 Logger = Mock.Of<ILogger<PersistedExternalServiceController>>(),
							 ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(),
							 SuspendSignal = suspendSignal,
							 ResumeExternalService = null
						 };

		await controller.InitializeAsync();
		await Assert.ThrowsExactlyAsync<ExternalServiceSuspendedException>(async () => await controller.WaitForCompletion());
		externalCommunication.Verify(static communication => communication.TrySend(It.IsAny<IOutgoingEvent>()), Times.Never);
	}

	/// <summary>
	///     The suspend has closed the queue of the state machine: it does not learn that the service has ended or failed. The
	///     invoke is kept, or the resumed state machine would wait for its end forever; a result is kept with it.
	/// </summary>
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task ServiceThatEndsWhenTheSuspendedMachineTakesNoEvent_IsSuspended(bool succeeds)
	{
		var service = new Mock<IExternalService>();
		service.Setup(static value => value.GetResult())
			   .Returns(succeeds ? new ValueTask<DataModelValue>("result") : ValueTask.FromException<DataModelValue>(new InvalidOperationException("service failed")));
		var suspendSignal = new SuspendSignal();
		suspendSignal.Suspend();
		var communication = new Mock<IExternalCommunication>();
		communication.Setup(static value => value.TrySend(It.IsAny<IOutgoingEvent>())).Returns(ValueTask.FromException<SendStatus>(new ChannelClosedException()));
		var recorder = new LogRecorder<PersistedExternalServiceController>();
		var controller = new PersistedExternalServiceController
						 {
							 ExternalService = service.Object,
							 DataConverter = new DataConverter(caseSensitivity: null),
							 ExternalCommunication = communication.Object,
							 LoggerBase = Mock.Of<ILogger<ExternalServiceController>>(),
							 Logger = recorder,
							 ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(static value => value.InvokeId == InvokeId.FromString("invoke")),
							 SuspendSignal = suspendSignal,
							 ResumeExternalService = null
						 };

		await controller.InitializeAsync();

		var suspended = await Assert.ThrowsExactlyAsync<ExternalServiceSuspendedException>(async () => await controller.WaitForCompletion());
		Assert.AreEqual(succeeds ? "result" : null, suspended.Result?.AsString());

		// The state machine gets the result later; nobody else tells why the service failed.
		var record = recorder.Records.Single();
		Assert.AreEqual(succeeds ? Level.Debug : Level.Warning, record.Level);
		Assert.AreEqual(succeeds ? typeof(ChannelClosedException) : typeof(InvalidOperationException), record.Entity?.GetType());
	}

	/// <summary>
	///     A result the state machine did not take is told after the resume, once it is taken: the service does not run again,
	///     and the invoke is not kept any more. The log is written anew in between.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task ResultThatWasNotTaken_IsToldByTheResumeThatCanTellIt_AndTheServiceDoesNotRunAgain()
	{
		await using var storage = new TestTransactionalStorage();
		var ended = CreateInvokeData();
		var service = new Mock<IExternalService>();
		service.SetupSequence(static value => value.GetResult())
			   .Returns(new ValueTask<DataModelValue>(DataModelValue.Undefined))
			   .Returns(ValueTask.FromException<DataModelValue>(new ExternalServiceSuspendedException { Owner = new object(), Result = "result" }));
		var monitor = new CapturingTaskMonitor();
		var collection = CreateCollection();

		await using (var manager = await CreateScopeManager(storage, collection, service.Object, monitor))
		{
			await (await manager.Start(CreateExternalServiceClass(CreateInvokeData("another"), collection), CancellationToken.None)).WaitForCompletion();
			var result = await manager.Start(CreateExternalServiceClass(ended, collection), CancellationToken.None);
			await Assert.ThrowsExactlyAsync<ExternalServiceSuspendedException>(async () => await result.WaitForCompletion());
		}

		var started = new List<InvokeData>();
		var events = new List<IIncomingEvent>();
		var recorder = new LogRecorder<PersistedExternalServiceScopeManager>();
		var closedQueue = new Mock<IEventDispatcher>();
		closedQueue.Setup(static value => value.Dispatch(It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>())).Returns(ValueTask.FromException(new ChannelClosedException()));
		var queue = new Mock<IEventDispatcher>();
		queue.Setup(static value => value.Dispatch(It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
			 .Callback((IIncomingEvent value, CancellationToken _) => events.Add(value))
			 .Returns(default(ValueTask));

		await Resume(closedQueue.Object);
		Assert.AreEqual(expected: 1, recorder.Records.Count(static record => record.Level == Level.Error));
		await Resume(queue.Object);
		await Resume(queue.Object);

		var told = events.Single();
		Assert.AreEqual(EventName.GetDoneInvokeName(ended.InvokeId), told.Name);
		Assert.AreEqual(ended.InvokeId, told.InvokeId);
		Assert.AreEqual(new FullUri(Const.ScxmlIoProcessorBaseUri, relativeUri: "#_invoke"), told.Origin);
		Assert.AreEqual(Const.ScxmlIoProcessorId, told.OriginType);
		Assert.AreEqual(expected: "result", told.Data.AsString());
		Assert.IsEmpty(started);
		Assert.AreEqual(expected: 1, recorder.Records.Count(static record => record.Level == Level.Error));

		async Task Resume(IEventDispatcher eventDispatcher)
		{
			await using var manager = await CreateScopeManager(
				storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), started.Add, logger: recorder, eventDispatcher: eventDispatcher);
			await manager.InitializeAsync();
		}
	}

	[TestMethod]
	public async Task FailedAddCheckpointRollsBackRecordAndAllowsRetry()
	{
		await using var storage = new TestTransactionalStorage { FailCheckPointNumber = 1 };
		var completion = new TaskCompletionSource<DataModelValue>(TaskCreationOptions.RunContinuationsAsynchronously);
		var service = new Mock<IExternalService>();
		service.Setup(value => value.GetResult()).Returns(new ValueTask<DataModelValue>(completion.Task));
		var monitor = new CapturingTaskMonitor();
		var dispatcher = CreateCollection();
		await using var manager = await CreateScopeManager(storage, dispatcher, service.Object, monitor);
		var invoke = CreateInvokeData("retry");
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await manager.Start(CreateExternalServiceClass(invoke, dispatcher), CancellationToken.None));
		Assert.IsFalse(new Bucket(storage).Nested(0).TryGet(key: 0, out int _));
		service.Verify(value => value.GetResult(), Times.Never);
		var result = await manager.Start(CreateExternalServiceClass(invoke, dispatcher), CancellationToken.None);
		completion.SetResult(DataModelValue.Undefined);
		await result.WaitForCompletion();
		await Task.WhenAll(monitor.ForgottenTasks);
		Assert.AreEqual(expected: 3, storage.CheckPointCount);
	}

	[TestMethod]
	public async Task UnknownPersistedOperationIsRejected()
	{
		await using var storage = new TestTransactionalStorage();
		new Bucket(storage).Nested(0).Add(key: 0, value: 99);
		await using var manager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor());
		await Assert.ThrowsExactlyAsync<PersistenceException>(async () => await manager.InitializeAsync());
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task StartFailureRemovesRecordUnlessServiceWasSuspended(bool suspended)
	{
		await using var storage = new TestTransactionalStorage();
		var invoke = CreateInvokeData("start-failure");
		var dispatcher = new Mock<IExternalServiceCollection>();
		Exception expected = suspended ? new ExternalServiceSuspendedException { Owner = new object() } : new InvalidOperationException("registration failed");
		dispatcher.Setup(value => value.Register(invoke.InvokeId)).Throws(expected);
		await using var manager = await CreateScopeManager(storage, dispatcher.Object, Mock.Of<IExternalService>(), new CapturingTaskMonitor());

		if (suspended)
		{
			// A suspend is not a failure: the invoke stays kept, and its result tells it.
			var result = await manager.Start(CreateExternalServiceClass(invoke, dispatcher.Object), CancellationToken.None);
			Assert.AreSame(expected, await Assert.ThrowsAsync<Exception>(async () => await result.WaitForCompletion()));
		}
		else
		{
			// A start that fails is thrown to the machine, as without persistence, which raises an error event.
			var actual = await Assert.ThrowsAsync<Exception>(async () => await manager.Start(CreateExternalServiceClass(invoke, dispatcher.Object), CancellationToken.None));
			Assert.AreSame(expected, actual);
		}

		var resumed = new List<InvokeData>();
		var monitor = new CapturingTaskMonitor();
		await using var restarted = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), monitor, resumed.Add);
		await restarted.InitializeAsync();
		await Task.WhenAll(monitor.ForgottenTasks);
		Assert.HasCount(suspended ? 1 : 0, resumed);
	}

	[TestMethod]
	public async Task ResumedInvokeThatFailsToStart_IsLoggedAsAnErrorWithItsInvokeIdAndTypeOnly()
	{
		await using var storage = new TestTransactionalStorage();
		var invoke = CreateInvokeData("resumed-start-failure");
		await (await PersistSuspendedInvoke(storage, invoke)).DisposeAsync();

		var dispatcher = new Mock<IExternalServiceCollection>();
		var failure = new InvalidOperationException("registration failed");
		dispatcher.Setup(value => value.Register(invoke.InvokeId)).Throws(failure);
		var recorder = new LogRecorder<PersistedExternalServiceScopeManager>();
		await using var restarted = await CreateScopeManager(storage, dispatcher.Object, Mock.Of<IExternalService>(), new CapturingTaskMonitor(), logger: recorder);

		await restarted.InitializeAsync();

		var record = recorder.Records.Single(r => r.Level is Level.Warning or Level.Error);
		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(StartFailedEventId, record.EventId);
		Assert.Contains(substring: "resumed-start-failure", record.Message!);
		Assert.AreSame(failure, record.Entity);
	}

	[TestMethod]
	public async Task InvokeWhoseEndIsNotWritten_IsLoggedAsAnErrorWithItsInvokeId()
	{
		await using var storage = new TestTransactionalStorage { FailCheckPointNumber = 2 };
		var invoke = CreateInvokeData("end-not-written");
		var dispatcher = CreateCollection();
		var recorder = new LogRecorder<PersistedExternalServiceScopeManager>();
		await using var manager = await CreateScopeManager(storage, dispatcher, Mock.Of<IExternalService>(), new CapturingTaskMonitor(), logger: recorder);

		var result = await manager.Start(CreateExternalServiceClass(invoke, dispatcher), CancellationToken.None);
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await result.WaitForCompletion());

		var record = recorder.Records.Single(r => r.Level is Level.Warning or Level.Error);
		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(EndNotWrittenEventId, record.EventId);
		Assert.Contains(substring: "end-not-written", record.Message!);
		Assert.IsInstanceOfType<InvalidOperationException>(record.Entity);
	}

	[TestMethod]
	public async Task CompactionRetainsSuspendedInvokeWhileDroppingCompletedInvoke()
	{
		await using var storage = new TestTransactionalStorage();
		var completed = CreateInvokeData("completed");
		var suspended = CreateInvokeData("suspended");
		var service = new Mock<IExternalService>();
		service.SetupSequence(value => value.GetResult())
			   .Returns(new ValueTask<DataModelValue>(DataModelValue.Undefined))
			   .Returns(ValueTask.FromException<DataModelValue>(new ExternalServiceSuspendedException { Owner = new object() }));
		var monitor = new CapturingTaskMonitor();
		var dispatcher = CreateCollection();
		await using var manager = await CreateScopeManager(storage, dispatcher, service.Object, monitor);
		var first = await manager.Start(CreateExternalServiceClass(completed, dispatcher), CancellationToken.None);
		await first.WaitForCompletion();
		var second = await manager.Start(CreateExternalServiceClass(suspended, dispatcher), CancellationToken.None);
		await Assert.ThrowsExactlyAsync<ExternalServiceSuspendedException>(async () => await second.WaitForCompletion());
		await Task.WhenAll(monitor.ForgottenTasks);
		var resumed = new List<InvokeData>();
		var resumedMonitor = new CapturingTaskMonitor();
		await using var restarted = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), resumedMonitor, resumed.Add);
		await restarted.InitializeAsync();
		await Task.WhenAll(resumedMonitor.ForgottenTasks);
		Assert.AreEqual(suspended.InvokeId, resumed.Single().InvokeId);
		Assert.AreEqual(expected: 1, storage.ShrinkCount);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task StateWrittenIntoTheAddRecordByCompaction_IsReadByAStartThatDoesNotCompact()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData();
		var suspended = static (IExternalServiceState _) => Task.FromException<string>(new ExternalServiceSuspendedException { Owner = new object() });

		var firstMonitor = new CapturingTaskMonitor();
		var firstDispatcher = CreateCollection();
		await using var firstManager = await CreateScopeManager(storage, firstDispatcher, Mock.Of<IExternalService>(), firstMonitor);
		await firstManager.Start(
			new ProbeExternalServiceClass(
				invokeData, async state =>
							{
								await state.SetStateProperty(property: "step", value: "written");

								throw new ExternalServiceSuspendedException { Owner = new object() };
							}),
			CancellationToken.None);
		await Task.WhenAll(firstMonitor.ForgottenTasks);

		var secondMonitor = new CapturingTaskMonitor();
		await using var secondManager = await CreateScopeManager(
			storage, CreateCollection(), Mock.Of<IExternalService>(), secondMonitor,
			createResumeClass: data => new ProbeResumeExternalServiceClass(data, suspended));
		await secondManager.InitializeAsync();
		await Task.WhenAll(secondMonitor.ForgottenTasks);

		Assert.AreEqual(expected: 1, storage.ShrinkCount);

		var observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		var thirdMonitor = new CapturingTaskMonitor();
		await using var thirdManager = await CreateScopeManager(
			storage, CreateCollection(), Mock.Of<IExternalService>(), thirdMonitor,
			createResumeClass: data => new ProbeResumeExternalServiceClass(
								   data, state =>
										 {
											 observed.SetResult(state.State["step"].AsString());

											 return Task.FromResult(string.Empty);
										 }));
		await thirdManager.InitializeAsync();

		Assert.AreEqual(expected: "written", await observed.Task);
		await Task.WhenAll(thirdMonitor.ForgottenTasks);
		Assert.AreEqual(expected: 1, storage.ShrinkCount);
	}

	/// <summary>
	///     The state machine has left the state of the invoke. When the host is suspended before the cancelled service ended,
	///     the next host starts the invoke again, and the state that is entered again gets an error for its own invoke.
	/// </summary>
	[TestMethod]
	public async Task CancelledInvokeWhoseServiceIsStillEnding_IsNotStartedByTheNextHost()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData("cancelled");
		var ending = new TaskCompletionSource<DataModelValue>();
		var service = new Mock<IExternalService>();
		service.Setup(static value => value.GetResult()).Returns(() => new ValueTask<DataModelValue>(ending.Task));
		var dispatcher = CreateCollection();
		await using var firstManager = await CreateScopeManager(storage, dispatcher, service.Object, new CapturingTaskMonitor());
		await firstManager.Start(CreateExternalServiceClass(invokeData, dispatcher), CancellationToken.None);

		await firstManager.Cancel(invokeData.InvokeId, reason: null, CancellationToken.None);

		var restartedInvokes = new List<InvokeData>();
		await using var nextManager = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), restartedInvokes.Add);
		await nextManager.InitializeAsync();

		Assert.IsEmpty(restartedInvokes);
	}

	/// <summary>
	///     The state machine already knows that the invoke has ended. If the manager is disposed on a suspend before this is
	///     written, the next host starts the invoke again.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task ManagerDisposedWhileTheEndOfAnInvokeIsWritten_WaitsUntilItIsWritten()
	{
		await using var storage = new TestTransactionalStorage();
		var invokeData = CreateInvokeData("ended");
		var ending = new TaskCompletionSource<DataModelValue>();
		var service = new Mock<IExternalService>();
		service.Setup(static value => value.GetResult()).Returns(() => new ValueTask<DataModelValue>(ending.Task));
		var dispatcher = CreateCollection();
		await using var manager = await CreateScopeManager(storage, dispatcher, service.Object, new CapturingTaskMonitor());
		await manager.Start(CreateExternalServiceClass(invokeData, dispatcher), CancellationToken.None);
		await storage.WaitForCheckPoints(1);

		var written = new TaskCompletionSource();
		storage.CheckPointEnd = written.Task;
		ending.SetResult(DataModelValue.Undefined);
		await storage.WaitForCheckPoints(1);
		var disposing = manager.DisposeAsync().AsTask();

		Assert.IsFalse(disposing.IsCompleted);

		written.SetResult();
		await disposing;
	}

	[TestMethod]
	public async Task FailedRemovalCheckpointRollsBackRemovalAndPreservesInvokeForRestart()
	{
		await using var storage = new TestTransactionalStorage { FailCheckPointNumber = 2 };
		var invoke = CreateInvokeData("removal-failure");
		var dispatcher = new Mock<IExternalServiceCollection>();
		dispatcher.Setup(value => value.Register(invoke.InvokeId)).Throws(new InvalidOperationException("registration failed"));
		await using var manager = await CreateScopeManager(storage, dispatcher.Object, Mock.Of<IExternalService>(), new CapturingTaskMonitor());
		var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await manager.Start(CreateExternalServiceClass(invoke, dispatcher.Object), CancellationToken.None));
		Assert.AreEqual(expected: "checkpoint failed", failure.Message);
		Assert.IsFalse(new Bucket(storage).Nested(1).TryGet(key: 0, out int _));
		var resumed = new List<InvokeData>();
		var monitor = new CapturingTaskMonitor();
		await using var restarted = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), monitor, resumed.Add);
		await restarted.InitializeAsync();
		await Task.WhenAll(monitor.ForgottenTasks);
		Assert.AreEqual(invoke.InvokeId, resumed.Single().InvokeId);
	}

	[TestMethod]
	public async Task CompletionCleanupFailureIsPropagatedAndPersistedInvokeIsRemoved()
	{
		await using var storage = new TestTransactionalStorage();
		var invoke = CreateInvokeData("cleanup-failure");
		var dispatcher = new Mock<IExternalServiceCollection>();
		var failure = new InvalidOperationException("unregister failed");
		dispatcher.Setup(value => value.Unregister(invoke.InvokeId)).Throws(failure);
		var service = new Mock<IExternalService>();
		service.Setup(value => value.GetResult()).Returns(new ValueTask<DataModelValue>(DataModelValue.Undefined));
		var monitor = new CapturingTaskMonitor();
		await using var manager = await CreateScopeManager(storage, dispatcher.Object, service.Object, monitor);
		var result = await manager.Start(CreateExternalServiceClass(invoke, dispatcher.Object), CancellationToken.None);
		Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await result.WaitForCompletion()));
		await Task.WhenAll(monitor.ForgottenTasks);
		var resumed = new List<InvokeData>();
		await using var restarted = await CreateScopeManager(storage, CreateCollection(), Mock.Of<IExternalService>(), new CapturingTaskMonitor(), resumed.Add);
		await restarted.InitializeAsync();
		Assert.IsEmpty(resumed);
	}

	private static InvokeData CreateInvokeData(string id = "invoke") =>
		new(
			InvokeId.FromString(id, "unique-" + id),
			new FullUri("urn:service"),
			new Uri(uriString: "relative/source", UriKind.Relative),
			RawContent: "<content />",
			DataModelValue.FromObject(new DataModelList { ["content"] = 42 }),
			DataModelValue.FromObject(new DataModelList { ["parameter"] = "value" }));

	private static void AssertDataModelListEqual(DataModelValue expected, DataModelValue actual)
	{
		Assert.AreEqual(expected.ToString(CultureInfo.InvariantCulture), actual.ToString(CultureInfo.InvariantCulture));
	}

	private static PersistedExternalServiceController CreateController(IExternalService externalService,
																	   InvokeId invokeId,
																	   IExternalCommunication externalCommunication,
																	   bool resume = false,
																	   ISuspendSignal? suspendSignal = null,
																	   ILogger<PersistedExternalServiceController>? logger = null) =>
		new()
		{
			ExternalService = externalService,
			DataConverter = new DataConverter(caseSensitivity: null),
			ExternalCommunication = externalCommunication,
			LoggerBase = Mock.Of<ILogger<ExternalServiceController>>(),
			Logger = logger ?? Mock.Of<ILogger<PersistedExternalServiceController>>(),
			ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(value => value.InvokeId == invokeId),
			SuspendSignal = suspendSignal ?? Mock.Of<ISuspendSignal>(),
			ResumeExternalService = resume ? Mock.Of<IResumeExternalService>() : null
		};

	private static ExternalServiceCollection CreateCollection() =>
		new()
		{
			DeadLetterQueue = Mock.Of<IDeadLetterQueue<IExternalServiceCollection>>(),
			ExternalServiceGlobalCollection = Mock.Of<IExternalServiceGlobalCollection>()
		};

	private static async ValueTask<PersistedExternalServiceScopeManager> PersistSuspendedInvoke(ITransactionalStorage storage, InvokeData invokeData)
	{
		var externalService = new Mock<IExternalService>();
		externalService.Setup(static service => service.GetResult())
					   .Returns(ValueTask.FromException<DataModelValue>(new ExternalServiceSuspendedException { Owner = new object() }));
		var taskMonitor = new CapturingTaskMonitor();
		var dispatcher = CreateCollection();
		var scopeManager = await CreateScopeManager(storage, dispatcher, externalService.Object, taskMonitor);

		await scopeManager.Start(CreateExternalServiceClass(invokeData, dispatcher), CancellationToken.None);
		await Task.WhenAll(taskMonitor.ForgottenTasks);

		return scopeManager;
	}

	private static async ValueTask<PersistedExternalServiceScopeManager> CreateScopeManager(ITransactionalStorage storage,
																							IExternalServiceCollection dispatcher,
																							IExternalService externalService,
																							ITaskMonitor taskMonitor,
																							Action<InvokeData>? onStart = null,
																							Func<InvokeData, ResumeExternalServiceClass>? createResumeClass = null,
																							ISuspendSignal? suspendSignal = null,
																							IExternalCommunication? externalCommunication = null,
																							ILogger<PersistedExternalServiceScopeManager>? logger = null,
																							IEventDispatcher? eventDispatcher = null)
	{
		var communication = externalCommunication ?? Mock.Of<IExternalCommunication>(value => value.TrySend(It.IsAny<IOutgoingEvent>()) == new ValueTask<SendStatus>(SendStatus.Sent));
		var converter = new DataConverter(caseSensitivity: null);
		var services = new ServiceCollection();
		services.AddConstant(externalService);
		services.AddConstant(converter);
		services.AddConstant(communication);
		services.AddConstant(suspendSignal ?? Mock.Of<ISuspendSignal>());
		services.AddConstant(Mock.Of<ILogger<ExternalServiceController>>());
		services.AddConstant(Mock.Of<ILogger<PersistedExternalServiceController>>());
		services.AddSharedImplementation<PersistedExternalServiceController>(SharedWithin.Scope).For<IExternalServiceController>();
		var provider = services.BuildProvider();

		var scopeManager = new PersistedExternalServiceScopeManager
						   {
							   LoggerBase = Mock.Of<ILogger<ExternalServiceScopeManager>>(),
							   Storage = storage,
							   Logger = logger ?? Mock.Of<ILogger<PersistedExternalServiceScopeManager>>(),
							   ResumeExternalServiceClassFactory = invokeData =>
																   {
																	   onStart?.Invoke(invokeData);

																	   return new ValueTask<ResumeExternalServiceClass>(
																		   createResumeClass?.Invoke(invokeData)
																		   ?? CreateResumeExternalServiceClass(
																			   invokeData,
																			   dispatcher));
																   },
							   ServiceScopeFactory = await provider.GetRequiredService<IServiceScopeFactory>(),
							   ExternalServiceCollection = dispatcher,
							   TaskMonitor = taskMonitor,
							   DisposeToken = new DisposeToken(),
							   EventDispatcher = eventDispatcher ?? Mock.Of<IEventDispatcher>(),
							   DataConverter = converter
						   };

		return scopeManager;
	}

	private static ExternalServiceClass CreateExternalServiceClass(InvokeData invokeData, IExternalServiceCollection _) =>
		new(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(service => service.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>());

	private static ResumeExternalServiceClass CreateResumeExternalServiceClass(InvokeData invokeData, IExternalServiceCollection _) =>
		new(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(service => service.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>());

	[ExcludeFromCodeCoverage]

	/// <summary>A service that runs <see cref="StateProbe.Run" /> with the state of its invoke and ends with what it returns.</summary>
	private sealed class StateProbeService : IExternalService, IResumableExternalService
	{
		public required IExternalServiceState State { private get; [SetByIoC] init; }

		public required StateProbe Probe { private get; [SetByIoC] init; }

	#region Interface IExternalService

		public async ValueTask<DataModelValue> GetResult() => await Probe.Run(State);

		public ValueTask Destroy(Exception? reason = null) => default;

	#endregion

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState() => default;

	#endregion
	}

	private sealed class StateProbe(Func<IExternalServiceState, Task<string>> run)
	{
		public Task<string> Run(IExternalServiceState state) => run(state);
	}

	private sealed class ProbeExternalServiceClass(InvokeData invokeData, Func<IExternalServiceState, Task<string>> run)
		: ExternalServiceClass(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(service => service.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>())
	{
		public override void AddServices(IServiceCollection services)
		{
			base.AddServices(services);

			services.AddConstant(new StateProbe(run));
			services.AddImplementation<StateProbeService>().For<IExternalService>();
		}
	}

	private sealed class ProbeResumeExternalServiceClass(InvokeData invokeData, Func<IExternalServiceState, Task<string>> run)
		: ResumeExternalServiceClass(
			invokeData,
			Mock.Of<IEventDispatcher>(),
			Mock.Of<IStateMachineSessionId>(service => service.SessionId == SessionId.FromString("parent")),
			Mock.Of<IStateMachineLocation>(),
			Mock.Of<ICaseSensitivity>(),
			Mock.Of<IEventScheduler>(),
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>())
	{
		public override void AddServices(IServiceCollection services)
		{
			base.AddServices(services);

			services.AddConstant(new StateProbe(run));
			services.AddImplementation<StateProbeService>().For<IExternalService>();
		}
	}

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

	private sealed class TestTransactionalStorage : ITransactionalStorage
	{
		private readonly SemaphoreSlim _checkPoints = new(initialCount: 0);

		private readonly InMemoryStorage _storage = new(writeOnly: false);

		public int? FailCheckPointNumber { get; init; }

		/// <summary>A checkpoint that has started ends with this task.</summary>
		public Task CheckPointEnd { private get; set; } = Task.CompletedTask;

		public int CheckPointCount { get; private set; }

		public int ShrinkCount { get; private set; }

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

		public ValueTask CheckPoint(int level)
		{
			CheckPointCount++;

			if (CheckPointCount == FailCheckPointNumber)
			{
				throw new InvalidOperationException("checkpoint failed");
			}

			_checkPoints.Release();

			return new ValueTask(CheckPointEnd);
		}

		public ValueTask Shrink()
		{
			ShrinkCount++;

			return ValueTask.CompletedTask;
		}

	#endregion

		/// <summary>
		///     Waits for the next <paramref name="count" /> checkpoints. The end of a resumed invoke is written after the
		///     background task of the invoke ended, and nobody gets a task for it: only its checkpoint tells that it is written.
		/// </summary>
		public async Task WaitForCheckPoints(int count)
		{
			for (var i = 0; i < count; i++)
			{
				await _checkPoints.WaitAsync();
			}
		}
	}
}
