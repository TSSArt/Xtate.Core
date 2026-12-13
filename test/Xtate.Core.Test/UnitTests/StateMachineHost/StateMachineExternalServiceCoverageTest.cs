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
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class StateMachineExternalServiceCoverageTest
{
	[TestMethod]
	public async Task RawScxmlExecutionCreatesChildRoutesEventsAndSynchronousDisposeDestroysIt()
	{
		const string scxml = "<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'/>";
		var scopeManager = new Mock<IStateMachineScopeManager>();
		var collection = new Mock<IStateMachineCollection>();
		StateMachineClass? child = null;
		scopeManager.Setup(s => s.Execute(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
					.Callback<StateMachineClass, SecurityContext>((stateMachineClass, _) => child = stateMachineClass)
					.ReturnsAsync(new DataModelValue("result"));
		var service = CreateService(scopeManager.Object, collection.Object, source: null, scxml, DataModelValue.Undefined);

		Assert.AreEqual(expected: "result", (await ((IExternalService)service).GetResult()).AsString());
		var scxmlChild = child as ScxmlStringInvokedStateMachine;
		Assert.IsNotNull(scxmlChild);
		Assert.AreEqual(expected: "unique-child", scxmlChild.SessionId.Value);
		Assert.AreEqual(new Uri("https://example.test/parent.scxml"), ((IStateMachineLocation)scxmlChild).Location);
		Assert.AreEqual(expected: "parameters", ((IStateMachineArguments)scxmlChild).Arguments.AsString());
		AssertChildContext(scxmlChild);

		var incomingEvent = Mock.Of<IIncomingEvent>();
		await ((IEventDispatcher)service).Dispatch(incomingEvent, CancellationToken.None);
		collection.Verify(c => c.Dispatch(scxmlChild.SessionId, incomingEvent, It.IsAny<CancellationToken>()), Times.Once);

		service.Dispose();
		service.Dispose();
		collection.Verify(c => c.Destroy(scxmlChild.SessionId, null), Times.Once);
	}

	[TestMethod]
	public async Task SourceExecutionCreatesLocationChildAndAsynchronousDisposeDestroysIt()
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		var collection = new Mock<IStateMachineCollection>();
		StateMachineClass? child = null;
		scopeManager.Setup(s => s.Execute(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
					.Callback<StateMachineClass, SecurityContext>((stateMachineClass, _) => child = stateMachineClass)
					.ReturnsAsync(DataModelValue.Null);
		var service = CreateService(
			scopeManager.Object,
			collection.Object,
			new Uri(uriString: "child.scxml", UriKind.Relative),
			rawContent: null,
			DataModelValue.Undefined);

		await ((IExternalService)service).GetResult();
		var locationChild = child as LocationInvokedStateMachine;
		Assert.IsNotNull(locationChild);
		Assert.AreEqual(expected: "unique-child", locationChild.SessionId.Value);
		Assert.AreEqual(new Uri("https://example.test/child.scxml"), ((IStateMachineLocation)locationChild).Location);
		Assert.AreEqual(expected: "parameters", ((IStateMachineArguments)locationChild).Arguments.AsString());
		AssertChildContext(locationChild);

		await service.DisposeAsync();
		await service.DisposeAsync();
		collection.Verify(c => c.Destroy(locationChild.SessionId, null), Times.Once);
	}

	[TestMethod]
	public async Task ContentStringIsUsedWhenRawContentIsMissingAndMissingSourceFails()
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(s => s.Execute(It.IsAny<ScxmlStringInvokedStateMachine>(), It.IsAny<SecurityContext>()))
					.ReturnsAsync(DataModelValue.Null);
		var collection = Mock.Of<IStateMachineCollection>();
		var fromContent = CreateService(scopeManager.Object, collection, source: null, rawContent: null, new DataModelValue("<scxml/>"));
		var missing = CreateService(scopeManager.Object, collection, source: null, rawContent: null, DataModelValue.Undefined);

		await ((IExternalService)fromContent).GetResult();
		scopeManager.Verify(s => s.Execute(It.IsAny<ScxmlStringInvokedStateMachine>(), It.IsAny<SecurityContext>()), Times.Once);
		await Assert.ThrowsExactlyAsync<InvalidOperationException>([ExcludeFromCodeCoverage] async () => await ((IExternalService)missing).GetResult());
	}

	[TestMethod]
	public void SessionIdEqualsOnlyItselfUntilMaterializedAndKeepsItsHashCode()
	{
		var invokeId = InvokeId.New(Identifier.FromString("state"), invokeId: null);
		var sessionId = CreateSessionId(invokeId);
		var hash = sessionId.GetHashCode();
		var keyed = new Dictionary<SessionId, string> { [sessionId] = "child" };

		Assert.IsTrue(sessionId.Equals(TestHelper.Opaque(sessionId)));
		Assert.IsFalse(SessionId.IsNullOrEmpty(sessionId));
		Assert.AreNotEqual(SessionId.New(), sessionId);
		Assert.AreNotEqual(sessionId, SessionId.New());

		var fromString = SessionId.FromString(sessionId.Value);

		Assert.AreEqual(invokeId.UniqueId.Value, fromString.Value);
		Assert.AreEqual(hash, sessionId.GetHashCode());
		Assert.AreEqual(hash, fromString.GetHashCode());
		Assert.IsTrue(sessionId.Equals(fromString));
		Assert.IsTrue(sessionId.Equals((object)fromString));
		Assert.IsTrue(fromString.Equals(sessionId));
		Assert.IsTrue(fromString == sessionId);
		Assert.AreEqual(expected: "child", keyed[fromString]);
		Assert.AreEqual(expected: "child", new Dictionary<SessionId, string> { [fromString] = "child" }[sessionId]);
		Assert.AreNotEqual(SessionId.FromString($"other-{hash:x8}"), sessionId);
	}

	[TestMethod]
	[DataRow("unique-child")]
	[DataRow("state.0123456789abcdef0123456789abcdef7fffffff")]
	[SuppressMessage(category: "ReSharper", checkId: "StringLiteralTypo")]
	public void SessionIdOfRestoredInvokeIdKeepsItsHashCodeAndEqualsSessionIdFromItsValue(string uniqueInvokeId)
	{
		var sessionId = CreateSessionId(InvokeId.FromString(invokeId: "child", uniqueInvokeId));
		var hash = sessionId.GetHashCode();
		var keyed = new Dictionary<SessionId, string> { [sessionId] = "child" };

		var fromString = SessionId.FromString(sessionId.Value);

		Assert.AreEqual(uniqueInvokeId, fromString.Value);
		Assert.AreEqual(hash, sessionId.GetHashCode());
		Assert.AreEqual(hash, fromString.GetHashCode());
		Assert.IsTrue(sessionId.Equals(fromString));
		Assert.IsTrue(fromString.Equals(sessionId));
		Assert.AreEqual(expected: "child", keyed[fromString]);
	}

	[TestMethod]
	public void ProviderRecognizesScxmlServicePrimaryAndAliasTypes()
	{
		IExternalServiceProvider provider = new StateMachineExternalService.Provider
											{
												ServiceFactoryFunc = static () => new ValueTask<StateMachineExternalService>((StateMachineExternalService)null!)
											};

		Assert.IsNotNull(provider.TryGetActivator(Const.ScxmlServiceTypeId));
		Assert.IsNotNull(provider.TryGetActivator(Const.ScxmlServiceAliasTypeId));
		Assert.IsNull(provider.TryGetActivator(Const.ScxmlRestrictedServiceAliasTypeId));
		Assert.IsNull(provider.TryGetActivator(new FullUri("urn:other")));

		IExternalServiceProvider restrictedProvider = new StateMachineExternalService.RestrictedProvider
													  {
														  ServiceFactoryFunc = static () => new ValueTask<StateMachineExternalService>((StateMachineExternalService)null!)
													  };

		Assert.IsNotNull(restrictedProvider.TryGetActivator(Const.ScxmlRestrictedServiceTypeId));
		Assert.IsNotNull(restrictedProvider.TryGetActivator(Const.ScxmlRestrictedServiceAliasTypeId));
		Assert.IsNull(restrictedProvider.TryGetActivator(Const.ScxmlServiceAliasTypeId));
	}

	private static SessionId CreateSessionId(InvokeId invokeId) =>
		CreateService(Mock.Of<IStateMachineScopeManager>(), Mock.Of<IStateMachineCollection>(), source: null, rawContent: null, DataModelValue.Undefined, invokeId)
			.SessionId;

	private static StateMachineExternalService CreateService(IStateMachineScopeManager scopeManager,
															 IStateMachineCollection collection,
															 Uri? source,
															 string? rawContent,
															 DataModelValue content,
															 InvokeId? invokeId = null)
	{
		var taskMonitor = new PassThroughTaskMonitor();
		invokeId ??= InvokeId.FromString(invokeId: "child", uniqueInvokeId: "unique-child");

		return new StateMachineExternalService
			   {
				   LoggerBase = Mock.Of<ILogger<StateMachineExternalService>>(),
				   StateMachineScopeManager = () => new ValueTask<IStateMachineScopeManager>(scopeManager),
				   StateMachineLocation = Mock.Of<IStateMachineLocation>(l => l.Location == new Uri("https://example.test/parent.scxml")),
				   StateMachineCollection = collection,
				   ParentStateMachineSessionId = Mock.Of<IStateMachineSessionId>(s => s.SessionId == SessionId.FromString("parent-session")),
				   ParentStateMachineHostData = Mock.Of<IStateMachineHostData>(),
				   ParentStateMachineInvokeData = Mock.Of<IStateMachineInvokeData>(),
				   ParentStateMachineRuntimeData = Mock.Of<IStateMachineRuntimeData>(),
				   ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(i => i.InvokeId == invokeId),
				   ExternalServiceType = Mock.Of<IExternalServiceType>(t => t.Type == new FullUri("scxml")),
				   TaskMonitor = taskMonitor,
				   SecurityContext = SecurityContext.Standard,
				   ExternalServiceSourceBase = new ExternalServiceSource(source, rawContent, content),
				   ExternalServiceParametersBase = new ExternalServiceParameters(new DataModelValue("parameters")),
				   TaskMonitorBase = taskMonitor,
				   DisposeTokenBase = new DisposeToken(CancellationToken.None)
			   };
	}

	private static void AssertChildContext(IInvokedStateMachine child)
	{
		Assert.AreEqual(SessionId.FromString("parent-session"), child.ParentSessionId);
		Assert.AreEqual(InvokeId.FromString(invokeId: "child", uniqueInvokeId: "unique-child"), child.InvokeId);
		Assert.AreEqual(new FullUri("scxml"), child.Type);
	}

	private sealed class ExternalServiceSource(Uri? source, string? rawContent, DataModelValue content) : IExternalServiceSource
	{
	#region Interface IExternalServiceSource

		public Uri? Source { get; } = source;

		public string? RawContent { get; } = rawContent;

		public DataModelValue Content { get; } = content;

	#endregion
	}

	private sealed class ExternalServiceParameters(DataModelValue parameters) : IExternalServiceParameters
	{
	#region Interface IExternalServiceParameters

		public DataModelValue Parameters { get; } = parameters;

	#endregion
	}

	[ExcludeFromCodeCoverage]
	private sealed class PassThroughTaskMonitor : ITaskMonitor
	{
	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) { }

		public void Forget(ValueTask valueTask, string? operation) { }

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) { }

	#endregion
	}
}
