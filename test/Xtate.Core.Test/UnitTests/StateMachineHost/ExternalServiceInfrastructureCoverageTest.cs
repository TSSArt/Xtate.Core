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
using Xtate.Interpreter;
using Xtate.Interpreter.Internal;
using Xtate.IoC.Tools;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class ExternalServiceInfrastructureCoverageTest
{
	[TestMethod]
	public async Task LocalCollectionDispatchesThroughAGloballyRegisteredController()
	{
		var id = InvokeId.FromString("global");
		var controller = new Mock<IExternalServiceController>();
		var global = new ExternalServiceGlobalCollection();
		global.SetExternalServiceController(id.UniqueId, controller.Object);
		var deadLetters = new Mock<IDeadLetterQueue<IExternalServiceCollection>>(MockBehavior.Strict);
		var collection = new ExternalServiceCollection { ExternalServiceGlobalCollection = global, DeadLetterQueue = deadLetters.Object };
		var message = new IncomingEvent { Name = (EventName)"global.event" };
		await collection.Dispatch(id, message, CancellationToken.None);
		controller.Verify(value => value.Dispatch(message, CancellationToken.None), Times.Once);
		deadLetters.VerifyNoOtherCalls();
	}

	[TestMethod]
	public async Task GlobalCollectionWaitsForRegisteredControllerDispatchesEventsAndUnregisters()
	{
		var collection = new ExternalServiceGlobalCollection();
		var invokeId = InvokeId.FromString(invokeId: "invoke", uniqueInvokeId: "unique-invoke");
		var uniqueInvokeId = invokeId.UniqueId;
		var sourceEvent = Mock.Of<IIncomingEvent>();
		var controller = new Mock<IExternalServiceController>();

		Assert.IsFalse(await collection.TryDispatch(uniqueInvokeId, sourceEvent, CancellationToken.None));

		collection.Register(uniqueInvokeId);
		var pendingDispatch = collection.TryDispatch(uniqueInvokeId, sourceEvent, CancellationToken.None).AsTask();
		Assert.IsFalse(pendingDispatch.IsCompleted);
		collection.SetExternalServiceController(uniqueInvokeId, controller.Object);

		Assert.IsTrue(await pendingDispatch);
		controller.Verify(c => c.Dispatch(sourceEvent, CancellationToken.None), Times.Once);

		var incomingEvent = new IncomingEvent { Name = (EventName)"event" };
		Assert.IsTrue(await collection.TryDispatch(uniqueInvokeId, incomingEvent, CancellationToken.None));
		controller.Verify(c => c.Dispatch(incomingEvent, CancellationToken.None), Times.Once);

		collection.Unregister(uniqueInvokeId);
		Assert.IsFalse(await collection.TryDispatch(uniqueInvokeId, sourceEvent, CancellationToken.None));
	}

	[TestMethod]
	public async Task GlobalCollectionTreatsControllerAsHandledAndReleasesRemovedPendingDispatch()
	{
		var collection = new ExternalServiceGlobalCollection();
		var directId = InvokeId.FromString("direct").UniqueId;
		var pendingId = InvokeId.FromString("pending").UniqueId;
		var incomingEvent = Mock.Of<IIncomingEvent>();

		collection.SetExternalServiceController(directId, Mock.Of<IExternalServiceController>());
		Assert.IsTrue(await collection.TryDispatch(directId, incomingEvent, CancellationToken.None));

		collection.Register(pendingId);
		var pendingDispatch = collection.TryDispatch(pendingId, incomingEvent, CancellationToken.None).AsTask();
		collection.Unregister(pendingId);
		Assert.IsFalse(await pendingDispatch);
	}

	[TestMethod]
	public async Task LocalCollectionRegistersControllersWithinStateMachineScope()
	{
		var deadLetters = new Mock<IDeadLetterQueue<IExternalServiceCollection>>();
		var collection = new ExternalServiceCollection
						 {
							 DeadLetterQueue = deadLetters.Object,
							 ExternalServiceGlobalCollection = Mock.Of<IExternalServiceGlobalCollection>()
						 };
		var invokeId = InvokeId.FromString(invokeId: "invoke", uniqueInvokeId: "unique-invoke");
		var sourceEvent = Mock.Of<IIncomingEvent>();
		var controller = new Mock<IExternalServiceController>();

		collection.Register(invokeId);
		var pendingDispatch = collection.Dispatch(invokeId, sourceEvent, CancellationToken.None).AsTask();
		Assert.IsFalse(pendingDispatch.IsCompleted);
		collection.SetController(invokeId, controller.Object);
		await pendingDispatch;

		controller.Verify(c => c.Dispatch(sourceEvent, CancellationToken.None), Times.Once);

		var incomingEvent = new IncomingEvent { Name = (EventName)"event" };
		await collection.Dispatch(invokeId, incomingEvent, CancellationToken.None);
		controller.Verify(c => c.Dispatch(incomingEvent, CancellationToken.None), Times.Once);

		collection.Unregister(invokeId);
	}

	[TestMethod]
	public async Task LocalCollectionDoesNotFallBackOutsideStateMachineScope()
	{
		var deadLetters = new Mock<IDeadLetterQueue<IExternalServiceCollection>>();
		var collection = new ExternalServiceCollection
						 {
							 DeadLetterQueue = deadLetters.Object,
							 ExternalServiceGlobalCollection = Mock.Of<IExternalServiceGlobalCollection>()
						 };
		var directId = InvokeId.FromString("direct");
		var missingId = InvokeId.FromString("missing");
		var incomingEvent = Mock.Of<IIncomingEvent>();

		collection.SetController(directId, Mock.Of<IExternalServiceController>());

		await collection.Dispatch(directId, incomingEvent, CancellationToken.None);
		await collection.Dispatch(missingId, incomingEvent, CancellationToken.None);

		deadLetters.Verify(d => d.Enqueue(missingId, incomingEvent), Times.Once);
	}

	[TestMethod]
	public async Task EventRouterDetectsProvidersCreatesParentRouterEventAndDispatchesInvokeTarget()
	{
		var matchingActivator = Mock.Of<IExternalServiceActivator>();
		var miss = new Mock<IExternalServiceProvider>();
		var match = new Mock<IExternalServiceProvider>();
		match.Setup(p => p.TryGetActivator(new FullUri("urn:service"))).Returns(matchingActivator);
		var sessionId = SessionId.FromString("session");
		var stateMachineSessionId = Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId);
		var collection = new Mock<IExternalServiceCollection>();
		var router = new ExternalServiceEventRouter
					 {
						 ExternalServiceProviders = [miss.Object, match.Object],
						 StateMachineSessionId = stateMachineSessionId,
						 ExternalServiceCollection = collection.Object,
						 StateMachineRuntimeError = new StateMachineRuntimeError(new ScopeObject())
					 };

		Assert.IsFalse(router.CanHandle(type: null));
		Assert.IsFalse(router.CanHandle(new FullUri("urn:missing")));
		Assert.IsTrue(router.CanHandle(new FullUri("urn:service")));
		Assert.IsFalse(router.IsInternalTarget(new FullUri("#_invoke")));

		var outgoingEvent = Mock.Of<IOutgoingEvent>(e => e.Name == (EventName)"event" && e.Target == new FullUri("target"));
		var routerEvent = await router.GetRouterEvent(outgoingEvent, CancellationToken.None);
		Assert.AreSame(sessionId, routerEvent.SenderServiceId);
		Assert.AreEqual(Const.ScxmlIoProcessorId, routerEvent.OriginType);
		Assert.AreEqual(Const.ParentTarget, routerEvent.Origin);

		var dispatchEvent = Mock.Of<IRouterEvent>(e => e.Target == new FullUri("#_invoke"));
		await router.Dispatch(dispatchEvent, CancellationToken.None);
		collection.Verify(c => c.Dispatch(It.Is<InvokeId>(id => id.Value == "invoke"), dispatchEvent, CancellationToken.None), Times.Once);
	}

	[TestMethod]
	public async Task EventRouterRejectsMissingEmptyAndMalformedInvokeTargets()
	{
		var router = new ExternalServiceEventRouter
					 {
						 ExternalServiceProviders = [],
						 StateMachineSessionId = Mock.Of<IStateMachineSessionId>(),
						 ExternalServiceCollection = Mock.Of<IExternalServiceCollection>(),
						 StateMachineRuntimeError = new StateMachineRuntimeError(new ScopeObject())
					 };

		await Assert.ThrowsExactlyAsync<PlatformException>([ExcludeFromCodeCoverage] async () =>
															   await router.Dispatch(Mock.Of<IRouterEvent>(), CancellationToken.None));
		await Assert.ThrowsExactlyAsync<PlatformException>([ExcludeFromCodeCoverage] async () =>
															   await router.Dispatch(Mock.Of<IRouterEvent>(e => e.Target == new FullUri("#_")), CancellationToken.None));
		await Assert.ThrowsExactlyAsync<PlatformException>([ExcludeFromCodeCoverage] async () =>
															   await router.Dispatch(Mock.Of<IRouterEvent>(e => e.Target == new FullUri("invoke")), CancellationToken.None));
	}

	[TestMethod]
	public async Task FactorySkipsNonMatchingProvidersAndCreatesFromOnlyMatchingActivator()
	{
		var expectedService = Mock.Of<IExternalService>();
		var activator = new Mock<IExternalServiceActivator>();
		activator.Setup(static a => a.Create()).ReturnsAsync(expectedService);
		var miss = new Mock<IExternalServiceProvider>();
		var match = new Mock<IExternalServiceProvider>();
		match.Setup(p => p.TryGetActivator(new FullUri("urn:service"))).Returns(activator.Object);
		var factory = new ExternalServiceFactory
					  {
						  ServiceFactories = ToAsyncEnumerable(miss.Object, match.Object, miss.Object),
						  ExternalServiceType = Mock.Of<IExternalServiceType>(t => t.Type == new FullUri("urn:service"))
					  };

		Assert.AreSame(expectedService, await factory.CreateService());
		miss.Verify(p => p.TryGetActivator(new FullUri("urn:service")), Times.Exactly(2));
		match.Verify(p => p.TryGetActivator(new FullUri("urn:service")), Times.Once);
		activator.Verify(static a => a.Create(), Times.Once);
	}

	[TestMethod]
	public async Task FactoryRejectsMissingAndDuplicateMatchingProviders()
	{
		var type = Mock.Of<IExternalServiceType>(t => t.Type == new FullUri("urn:service"));
		var activator = Mock.Of<IExternalServiceActivator>();
		var first = new Mock<IExternalServiceProvider>();
		var second = new Mock<IExternalServiceProvider>();
		first.Setup(p => p.TryGetActivator(new FullUri("urn:service"))).Returns(activator);
		second.Setup(p => p.TryGetActivator(new FullUri("urn:service"))).Returns(activator);
		var missingFactory = new ExternalServiceFactory { ServiceFactories = ToAsyncEnumerable(first: Mock.Of<IExternalServiceProvider>()), ExternalServiceType = type };
		var duplicateFactory = new ExternalServiceFactory { ServiceFactories = ToAsyncEnumerable(first.Object, second.Object), ExternalServiceType = type };

		await Assert.ThrowsExactlyAsync<InvalidOperationException>([ExcludeFromCodeCoverage] async () => await missingFactory.CreateService());
		await Assert.ThrowsExactlyAsync<InvalidOperationException>([ExcludeFromCodeCoverage] async () => await duplicateFactory.CreateService());
	}

	[TestMethod]
	public async Task ScxmlIoProcessorHandlesIdsAliasesInternalTargetsAndStateMachineOrigin()
	{
		var sessionId = SessionId.FromString("session");
		var processor = CreateScxmlIoProcessor(invokeId: null, sessionId);
		IIoProcessor ioProcessor = processor;
		IEventRouter router = processor;

		Assert.AreEqual(Const.ScxmlIoProcessorId, ioProcessor.Id);
		Assert.AreEqual(new FullUri(Const.ScxmlIoProcessorBaseUri, relativeUri: "#_scxml_session"), ioProcessor.Target);
		Assert.IsTrue(router.CanHandle(type: null));
		Assert.IsTrue(router.CanHandle(Const.ScxmlIoProcessorId));
		Assert.IsTrue(router.CanHandle(Const.ScxmlIoProcessorAliasId));
		Assert.IsFalse(router.CanHandle(new FullUri("urn:other")));
		Assert.IsTrue(router.IsInternalTarget(Const.InternalTarget));
		Assert.IsTrue(router.IsInternalTarget(Const.ScxmlIoProcessorInternalTarget));
		Assert.IsFalse(router.IsInternalTarget(new FullUri("other")));

		var outgoingEvent = Mock.Of<IOutgoingEvent>(e => e.Name == (EventName)"event");
		var routerEvent = await router.GetRouterEvent(outgoingEvent, CancellationToken.None);
		Assert.AreSame(sessionId, routerEvent.SenderServiceId);
		Assert.AreEqual(Const.ScxmlIoProcessorId, routerEvent.OriginType);
		Assert.AreEqual(ioProcessor.Target, routerEvent.Origin);
	}

	[TestMethod]
	public async Task ScxmlIoProcessorUsesInvokeOriginAndDispatchesSelfParentSessionAndInvokeTargets()
	{
		var invokeId = InvokeId.FromString("source");
		var sessionId = SessionId.FromString("session");
		var parentSessionId = SessionId.FromString("parent");
		var internalDispatcher = new Mock<IInternalEventDispatcher<ScxmlIoProcessor>>();
		var processor = CreateScxmlIoProcessor(invokeId, sessionId, parentSessionId, internalDispatcher.Object);
		IIoProcessor ioProcessor = processor;
		IEventRouter router = processor;

		Assert.AreEqual(new FullUri(Const.ScxmlIoProcessorBaseUri, relativeUri: "#_source"), ioProcessor.Target);

		var selfEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(), CancellationToken.None);
		var parentEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == Const.ParentTarget), CancellationToken.None);
		var absoluteParentEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == Const.ScxmlIoProcessorParentTarget), CancellationToken.None);
		var sessionEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri("#_scxml_target")), CancellationToken.None);
		var invokeEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri("#_target")), CancellationToken.None);
		Assert.AreSame(sessionId, selfEvent.TargetServiceId);
		Assert.AreSame(parentSessionId, parentEvent.TargetServiceId);
		Assert.AreSame(parentSessionId, absoluteParentEvent.TargetServiceId);
		Assert.AreEqual(expected: "target", sessionEvent.TargetServiceId!.ToString());
		Assert.AreEqual(expected: "target", invokeEvent.TargetServiceId!.ToString());

		// An external service (not a state machine) is known by its invoke id; events to the invoking session carry it too.
		foreach (var routerEvent in new[] { selfEvent, parentEvent, absoluteParentEvent, sessionEvent, invokeEvent })
		{
			Assert.AreSame(invokeId, routerEvent.SenderServiceId);
		}

		Assert.AreSame(invokeId, parentEvent.InvokeId);
		Assert.AreSame(invokeId, absoluteParentEvent.InvokeId);
		Assert.IsNull(sessionEvent.InvokeId);
		Assert.IsNull(invokeEvent.InvokeId);

		await router.Dispatch(selfEvent, CancellationToken.None);
		await router.Dispatch(parentEvent, CancellationToken.None);
		await router.Dispatch(absoluteParentEvent, CancellationToken.None);
		await router.Dispatch(sessionEvent, CancellationToken.None);
		await router.Dispatch(invokeEvent, CancellationToken.None);

		internalDispatcher.Verify(d => d.Dispatch(sessionId, selfEvent, CancellationToken.None), Times.Once);
		internalDispatcher.Verify(d => d.Dispatch(parentSessionId, parentEvent, CancellationToken.None), Times.Once);
		internalDispatcher.Verify(d => d.Dispatch(parentSessionId, absoluteParentEvent, CancellationToken.None), Times.Once);
		internalDispatcher.Verify(d => d.Dispatch(It.Is<SessionId>(id => id.Value == "target"), sessionEvent, CancellationToken.None), Times.Once);
		internalDispatcher.Verify(d => d.Dispatch(It.Is<InvokeId>(id => id.Value == "target"), invokeEvent, CancellationToken.None), Times.Once);
	}

	[TestMethod]
	public async Task ScxmlIoProcessorOfInvokedStateMachineSendsFromSessionWithInvokeId()
	{
		var invokeId = InvokeId.FromString("source");
		var sessionId = SessionId.FromString("session");
		var parentSessionId = SessionId.FromString("parent");
		var processor = CreateScxmlIoProcessor(invokeId, sessionId, parentSessionId, invokedStateMachine: true);
		IIoProcessor ioProcessor = processor;
		IEventRouter router = processor;

		Assert.AreEqual(new FullUri(Const.ScxmlIoProcessorBaseUri, relativeUri: "#_scxml_session"), ioProcessor.Target);

		var selfEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(), CancellationToken.None);
		var parentEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == Const.ParentTarget), CancellationToken.None);
		var sessionEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri("#_scxml_target")), CancellationToken.None);
		var invokeEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri("#_target")), CancellationToken.None);
		var parentSessionEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri("#_scxml_parent")), CancellationToken.None);

		// A state machine, invoked or not, is known by its session id.
		foreach (var routerEvent in new[] { selfEvent, parentEvent, sessionEvent, invokeEvent, parentSessionEvent })
		{
			Assert.AreSame(sessionId, routerEvent.SenderServiceId);
			Assert.AreEqual(ioProcessor.Target, routerEvent.Origin);
		}

		// Only events to the invoking session carry the invoke id, whether addressed as #_parent or by its session id.
		Assert.AreSame(invokeId, parentEvent.InvokeId);
		Assert.AreSame(invokeId, parentSessionEvent.InvokeId);
		Assert.IsNull(selfEvent.InvokeId);
		Assert.IsNull(sessionEvent.InvokeId);
		Assert.IsNull(invokeEvent.InvokeId);

		Assert.AreSame(sessionId, selfEvent.TargetServiceId);
		Assert.AreSame(parentSessionId, parentEvent.TargetServiceId);
	}

	[TestMethod]
	public async Task ScxmlIoProcessorTakesTheOriginItGivesAsATarget()
	{
		var sender = SessionId.FromString("sender");
		var service = InvokeId.FromString("service");
		IIoProcessor ofSession = CreateScxmlIoProcessor(invokeId: null, sender);
		IIoProcessor ofService = CreateScxmlIoProcessor(service, sender);
		IEventRouter router = CreateScxmlIoProcessor(invokeId: null, SessionId.FromString("receiver"));

		// A state machine gets the origin as a string and sends to that string.
		var toSession = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri(ofSession.Target!.ToString())), CancellationToken.None);
		var toService = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri(ofService.Target!.ToString())), CancellationToken.None);

		Assert.AreEqual(sender, toSession.TargetServiceId);
		Assert.IsInstanceOfType<InvokeId>(toService.TargetServiceId);
		Assert.AreEqual(service.Value, ((InvokeId) toService.TargetServiceId).Value);
	}

	[TestMethod]
	public async Task ScxmlIoProcessorRejectsInvalidTargetsIncludingParentWithoutDispatcher()
	{
		IEventRouter router = CreateScxmlIoProcessor(invokeId: null, SessionId.FromString("session"));

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == new FullUri("invalid")), CancellationToken.None));
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == Const.ParentTarget), CancellationToken.None));
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await router.Dispatch(Mock.Of<IRouterEvent>(), CancellationToken.None));
	}

	private static ScxmlIoProcessor CreateScxmlIoProcessor(InvokeId? invokeId,
														   SessionId sessionId,
														   SessionId? parentSessionId = null,
														   IInternalEventDispatcher<ScxmlIoProcessor>? internalDispatcher = null,
														   bool invokedStateMachine = false) =>
		new()
		{
			SecurityContextBase = SecurityContext.FullAccess,
			InvokeIdBase = invokeId is null ? null
				: invokedStateMachine ? Mock.Of<IInvokedStateMachine>(i => i.InvokeId == invokeId)
				: Mock.Of<IExternalServiceInvokeId>(i => i.InvokeId == invokeId),
			SessionIdBase = Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId),
			StateMachineSessionId = Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId),
			ParentStateMachineSessionId = parentSessionId is not null
				? Mock.Of<IParentStateMachineSessionId>(p => p.ParentSessionId == parentSessionId)
				: null,
			InternalEventDispatcher = internalDispatcher ?? Mock.Of<IInternalEventDispatcher<ScxmlIoProcessor>>()
		};

	private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(params T[] first)
	{
		foreach (var item in first)
		{
			yield return item;

			await Task.Yield();
		}
	}
}
