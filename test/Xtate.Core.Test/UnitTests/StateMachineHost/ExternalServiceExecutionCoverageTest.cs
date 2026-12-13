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
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Scxml;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class ExternalServiceExecutionCoverageTest
{
	[TestMethod]
	public async Task ExternalServiceClassForwardsInvokeAndParentContextAndRegistersEveryForwardingService()
	{
		var invokeId = InvokeId.FromString(invokeId: "invoke", uniqueInvokeId: "unique-invoke");
		var invokeData = new InvokeData(
			invokeId,
			new FullUri("urn:service"),
			new Uri(uriString: "child.scxml", UriKind.Relative),
			RawContent: "raw",
			new DataModelValue("content"),
			new DataModelValue("parameters"));
		var targetDispatcher = new Mock<IEventDispatcher>();
		var sessionId = SessionId.FromString("session");
		var location = new Uri("https://example.test/parent.scxml");
		var parentScheduler = Mock.Of<IEventScheduler>();
		var serviceClass = new ExternalServiceClass(
			invokeData,
			targetDispatcher.Object,
			Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId),
			Mock.Of<IStateMachineLocation>(l => l.Location == location),
			Mock.Of<ICaseSensitivity>(c => c.CaseInsensitive),
			parentScheduler,
			Mock.Of<IStateMachineInvokeData>(), Mock.Of<IStateMachineRuntimeData>());

		Assert.AreSame(invokeId, ((IExternalServiceInvokeId)serviceClass).InvokeId);
		Assert.AreEqual(invokeData.Type, ((IExternalServiceType)serviceClass).Type);
		Assert.AreEqual(invokeData.Source, ((IExternalServiceSource)serviceClass).Source);
		Assert.AreEqual(invokeData.RawContent, ((IExternalServiceSource)serviceClass).RawContent);
		Assert.AreEqual(expected: "content", ((IExternalServiceSource)serviceClass).Content.AsString());
		Assert.AreEqual(expected: "parameters", ((IExternalServiceParameters)serviceClass).Parameters.AsString());
		Assert.AreSame(sessionId, ((IStateMachineSessionId)serviceClass).SessionId);
		Assert.AreSame(sessionId, ((IParentStateMachineSessionId)serviceClass).ParentSessionId);
		Assert.AreEqual(location, ((IStateMachineLocation)serviceClass).Location);
		Assert.IsTrue(((ICaseSensitivity)serviceClass).CaseInsensitive);

		var services = new ServiceCollection();
		serviceClass.AddServices(services);
		var provider = services.BuildProvider();
		await using var providerLifetime = (IAsyncDisposable)provider;
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IStateMachineSessionId>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IStateMachineLocation>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<ICaseSensitivity>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IExternalServiceInvokeId>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IExternalServiceType>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IExternalServiceSource>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IExternalServiceParameters>());
		Assert.AreSame(serviceClass, await provider.GetRequiredService<IParentStateMachineSessionId>());
		Assert.AreSame(parentScheduler, await provider.GetRequiredService<IEventScheduler>());
		Assert.IsNull(await provider.GetService<IStateMachineContext>());
		Assert.IsNull(await provider.GetService<IStateMachinePersistenceContext>());
		var dispatched = new List<IIncomingEvent>();
		targetDispatcher.Setup(value => value.Dispatch(It.IsAny<IIncomingEvent>(), CancellationToken.None))
						.Callback<IIncomingEvent, CancellationToken>((message, _) => dispatched.Add(message))
						.Returns(default(ValueTask));
		var original = new IncomingEvent { Name = EventName.FromString("parent.message"), Data = new DataModelValue("payload"), Type = EventType.Internal };
		var parentDispatcher = await provider.GetRequiredService<IParentEventDispatcher>();
		await parentDispatcher.Dispatch(original, CancellationToken.None);
		await parentDispatcher.Dispatch(original, CancellationToken.None);
		Assert.HasCount(expected: 2, dispatched);
		Assert.AreEqual(EventType.External, dispatched[0].Type);
		Assert.AreEqual(invokeId, dispatched[0].InvokeId);
		Assert.AreEqual(invokeData.Type, dispatched[0].OriginType);
		Assert.AreEqual(Const.ScxmlIoProcessorInvokeIdPrefix + invokeId.Value, dispatched[0].Origin!.ToString());
		Assert.AreSame(dispatched[0].Origin, dispatched[1].Origin);
		Assert.AreEqual(expected: "payload", dispatched[0].Data.AsString());
		Assert.AreEqual(EventType.Internal, original.Type);
	}

	[TestMethod]
	public async Task ControllerSendsDoneEventOnceAndPreservesResult()
	{
		var invokeId = InvokeId.FromString("invoke");
		var service = new Mock<IExternalService>();
		service.Setup(static s => s.GetResult()).ReturnsAsync(new DataModelValue("result"));
		var sentEvents = new List<IOutgoingEvent>();
		var communication = CreateCommunication(sentEvents, SendStatus.Sent);
		var controller = CreateController(invokeId, service.Object, communication.Object, Mock.Of<ILogger<ExternalServiceController>>());

		await controller.InitializeAsync();
		await controller.WaitForCompletion();
		await controller.WaitForCompletion();

		service.Verify(static s => s.GetResult(), Times.Once);
		Assert.AreEqual(expected: 1, controller.ExecuteCount);
		Assert.HasCount(expected: 1, sentEvents);
		Assert.AreEqual(EventName.GetDoneInvokeName(invokeId).ToString(), sentEvents[0].Name.ToString());
		Assert.AreEqual(expected: "result", sentEvents[0].Data.AsString());
		Assert.AreEqual(Const.ScxmlIoProcessorId, sentEvents[0].Type);
		Assert.AreEqual(Const.ParentTarget, sentEvents[0].Target);
	}

	[TestMethod]
	public async Task ControllerConvertsServiceExceptionToErrorExecutionEvent()
	{
		var failure = new InvalidOperationException("service failed");
		var service = new Mock<IExternalService>();
		service.Setup(static s => s.GetResult()).Returns(new ValueTask<DataModelValue>(Task.FromException<DataModelValue>(failure)));
		var sentEvents = new List<IOutgoingEvent>();
		var communication = CreateCommunication(sentEvents, SendStatus.Sent);
		var controller = CreateController(InvokeId.FromString("invoke"), service.Object, communication.Object, Mock.Of<ILogger<ExternalServiceController>>());

		await controller.InitializeAsync();
		await controller.WaitForCompletion();

		Assert.HasCount(expected: 1, sentEvents);
		Assert.AreEqual(EventName.GetErrorInvokeName(InvokeId.FromString("invoke")).ToString(), sentEvents[0].Name.ToString());
		Assert.AreNotEqual(DataModelValue.Undefined, sentEvents[0].Data);
	}

	[TestMethod]
	public async Task ControllerLogsOriginalAndSecondaryFailuresWhenErrorEventCannotBeSent()
	{
		var service = new Mock<IExternalService>();
		service.Setup(static s => s.GetResult()).ReturnsAsync(new DataModelValue("result"));
		var communication = new Mock<IExternalCommunication>();
		communication.Setup(static c => c.TrySend(It.IsAny<IOutgoingEvent>())).ReturnsAsync(SendStatus.Scheduled);
		var log = new RecordingLog();
		var controller = CreateController(InvokeId.FromString("invoke"), service.Object, communication.Object, log.CreateLogger<ExternalServiceController>());

		await controller.InitializeAsync();
		await controller.WaitForCompletion();

		communication.Verify(static c => c.TrySend(It.IsAny<IOutgoingEvent>()), Times.Exactly(2));

		var failed = log.Single(14101);
		var notDelivered = log.Single(14102);

		Assert.AreEqual(Level.Warning, failed.Level);
		Assert.Contains(substring: "InvokeId: [invoke]", failed.Message!);
		Assert.Contains(substring: "ExceptionType:", failed.Message!);
		Assert.AreEqual(Level.Error, notDelivered.Level);
	}

	[TestMethod]
	public async Task ControllerRecordsTheFailureOfTheServiceWithoutItsMessageAndCancellationAsDebug()
	{
		var failing = new Mock<IExternalService>();
		failing.Setup(static s => s.GetResult()).Returns(new ValueTask<DataModelValue>(Task.FromException<DataModelValue>(new InvalidOperationException("SECRET-VALUE"))));
		var cancelled = new Mock<IExternalService>();
		cancelled.Setup(static s => s.GetResult()).Returns(new ValueTask<DataModelValue>(Task.FromException<DataModelValue>(new OperationCanceledException())));
		var failingLog = new RecordingLog();
		var cancelledLog = new RecordingLog();

		foreach (var (service, log) in new[] { (failing.Object, failingLog), (cancelled.Object, cancelledLog) })
		{
			var controller = CreateController(InvokeId.FromString("invoke"), service, CreateCommunication([], SendStatus.Sent).Object, log.CreateLogger<ExternalServiceController>());

			await controller.InitializeAsync();
			await controller.WaitForCompletion();
		}

		var failed = failingLog.Single(14101);

		Assert.AreEqual(Level.Warning, failed.Level);
		Assert.AreEqual(expected: "InvalidOperationException", failed.ExceptionType);
		Assert.Contains(substring: "ExceptionType: [InvalidOperationException]", failed.Message!);
		Assert.DoesNotContain(substring: "SECRET-VALUE", failed.Message!);
		Assert.AreEqual(Level.Debug, cancelledLog.Single(14101).Level);
	}

	[TestMethod]
	public async Task ControllerDispatchesIncomingEventToExternalService()
	{
		var service = new Mock<IExternalService>();
		var eventDispatcher = service.As<IEventDispatcher>();
		var controller = CreateController(
			InvokeId.FromString("invoke"),
			service.Object,
			Mock.Of<IExternalCommunication>(),
			Mock.Of<ILogger<ExternalServiceController>>());
		var sourceEvent = Mock.Of<IIncomingEvent>();

		await controller.Dispatch(sourceEvent, CancellationToken.None);

		eventDispatcher.Verify(dispatcher => dispatcher.Dispatch(It.Is<IncomingEvent>(incomingEvent => !ReferenceEquals(incomingEvent, sourceEvent)), CancellationToken.None), Times.Once);

		var incomingEvent = new IncomingEvent();
		await controller.Dispatch(incomingEvent, CancellationToken.None);

		eventDispatcher.Verify(dispatcher => dispatcher.Dispatch(incomingEvent, CancellationToken.None), Times.Once);
	}

	[TestMethod]
	public async Task ControllerIgnoresDispatchWhenExternalServiceIsNotEventDispatcher()
	{
		var service = new Mock<IExternalService>(MockBehavior.Strict);
		var controller = CreateController(
			InvokeId.FromString("invoke"),
			service.Object,
			Mock.Of<IExternalCommunication>(),
			Mock.Of<ILogger<ExternalServiceController>>());

		await controller.Dispatch(Mock.Of<IIncomingEvent>(), CancellationToken.None);

		service.VerifyNoOtherCalls();
	}

	[TestMethod]
	public async Task StateMachineHostStartsInEnumerationOrderAndStopsInReverseOrder()
	{
		var calls = new List<string>();
		var first = new Mock<IIoProcessorHost>();
		var second = new Mock<IIoProcessorHost>();
		first.Setup(static h => h.Start()).Returns(() => Record(calls, value: "start-first"));
		first.Setup(static h => h.Stop()).Returns(() => Record(calls, value: "stop-first"));
		second.Setup(static h => h.Start()).Returns(() => Record(calls, value: "start-second"));
		second.Setup(static h => h.Stop()).Returns(() => Record(calls, value: "stop-second"));
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(static m => m.DestroyAll()).Returns(() => Record(calls, value: "destroy-all"));
		var concreteHost = new TestStateMachineHost
						   {
							   LoggerBase = Mock.Of<ILogger<Xtate.StateMachineHost.Services.StateMachineHost>>(),
							   IoProcessorHosts = ToAsyncEnumerable(first.Object, second.Object),
							   StateMachineScopeManager = scopeManager.Object
						   };
		IStateMachineHost host = concreteHost;

		await host.Start();
		await host.Stop();
		await host.Stop();

		CollectionAssert.AreEqual(new[] { "start-first", "start-second", "stop-second", "stop-first", "destroy-all", "destroy-all" }, calls);
		Assert.AreEqual(expected: 2, concreteHost.StopCount);
	}

	private static TestExternalServiceController CreateController(InvokeId invokeId,
																  IExternalService service,
																  IExternalCommunication communication,
																  ILogger<ExternalServiceController> logger) =>
		new()
		{
			ExternalService = service,
			DataConverter = new DataConverter(caseSensitivity: null),
			ExternalCommunication = communication,
			LoggerBase = logger,
			ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(i => i.InvokeId == invokeId)
		};

	private static Mock<IExternalCommunication> CreateCommunication(List<IOutgoingEvent> events, SendStatus status)
	{
		var communication = new Mock<IExternalCommunication>();
		communication.Setup(static c => c.TrySend(It.IsAny<IOutgoingEvent>()))
					 .Returns((IOutgoingEvent outgoingEvent) =>
							  {
								  events.Add(outgoingEvent);

								  return new ValueTask<SendStatus>(status);
							  });

		return communication;
	}

	private static ValueTask Record(List<string> calls, string value)
	{
		calls.Add(value);

		return ValueTask.CompletedTask;
	}

	private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(params T[] items)
	{
		foreach (var item in items)
		{
			yield return item;

			await Task.Yield();
		}
	}

	private sealed class TestExternalServiceController : ExternalServiceController
	{
		public int ExecuteCount { get; private set; }

		protected override async ValueTask Execute()
		{
			ExecuteCount++;

			await base.Execute();
		}
	}

	private sealed class TestStateMachineHost : Xtate.StateMachineHost.Services.StateMachineHost
	{
		public int StopCount { get; private set; }

		protected override async ValueTask Stop()
		{
			StopCount++;

			await base.Stop();
		}
	}
}
