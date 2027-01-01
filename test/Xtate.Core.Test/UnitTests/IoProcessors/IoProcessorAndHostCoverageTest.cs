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

// ReSharper disable UseAwaitUsing

using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoC.Tools;
using Xtate.IoProcessors;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.Services;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

[TestClass]
public class IoProcessorAndHostCoverageTest
{
	[TestMethod]
	public async Task StartingAfterLinkedCancellationReplacesTheCancelledWorkerToken()
	{
		using var cancellation = new CancellationTokenSource();
		var monitor = new CapturingTaskMonitor();
		var host = new TestIoProcessorHost
				   {
					   DisposeTokenBase = new DisposeToken(cancellation.Token), TaskMonitorBase = monitor
				   };
		await ((IIoProcessorHost)host).Start();
		var firstToken = host.CurrentToken;
		cancellation.Cancel();
		await ((IIoProcessorHost)host).Start();
		Assert.AreEqual(expected: 2, host.BackgroundCount);
		Assert.AreNotEqual(firstToken, host.CurrentToken);
		Assert.IsTrue(host.CurrentToken.IsCancellationRequested);
		await ((IIoProcessorHost)host).Stop();
	}

	[TestMethod]
	public async Task NamedPipeHostDispatchesReceivedEventAndStopsItsPendingReceive()
	{
		var name = "host-" + Guid.NewGuid().ToString("N");
		var controller = CreateNamedPipeController(name);
		var dispatcher = new Mock<IExternalEventDispatcher<NamedPipeIoProcessorHost>>();
		var monitor = new CapturingTaskMonitor();
		var host = new NamedPipeIoProcessorHost
				   {
					   Logger = Mock.Of<ILogger<NamedPipeIoProcessorHost>>(),
					   Options = Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == new NamedPipeIoProcessorOptions { Name = name }),
					   NamedPipeController = controller, ExternalEventDispatcher = dispatcher.Object,
					   DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor,
					   LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
				   };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var target = SessionId.FromString("receiver");
		await ((IIoProcessorHost)host).Start();

		try
		{
			await controller.SendEvent(host: null, name: null, target, new IncomingEvent { Type = EventType.External, Name = (EventName)"received", Data = "payload" }, timeout.Token);
			dispatcher.Verify(
				value => value.Dispatch(
					target,
					It.Is<IIncomingEvent>(message => message.Name.ToString() == "received" && message.Data.AsString() == "payload"),
					It.IsAny<CancellationToken>()), Times.Once);
		}
		finally
		{
			await ((IIoProcessorHost)host).Stop();
			await monitor.LastTask!.WaitAsync(timeout.Token);
		}
	}

	[TestMethod]
	public async Task ResilientHostStopsDuringRetryDelayWithoutStartingAnotherAttempt()
	{
		var monitor = new CapturingTaskMonitor();
		var log = new RecordingLog();
		var host = new TestResilientHost(int.MaxValue)
				   {
					   DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor, LoggerBase = log.CreateLogger<ResilientIoProcessorHostBase>()
				   };
		var stop = Task.CompletedTask;
		log.OnWrite = entry =>
					  {
						  // Not awaited here: the stop waits for the background process, which writes this record.
						  if (entry.EventId == 13001)
						  {
							  stop = ((IIoProcessorHost)host).Stop().AsTask();
						  }

						  return default;
					  };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await ((IIoProcessorHost)host).Start();
		await monitor.LastTask!.WaitAsync(timeout.Token);
		await stop.WaitAsync(timeout.Token);
		Assert.AreEqual(expected: 1, host.AttemptCount);
		Assert.AreEqual(expected: 1, log.Entries.Count(static entry => entry.EventId == 13001));
	}

	[TestMethod]
	public async Task HttpHostProcessesARequestAndStopsItsListenerAfterShutdown()
	{
		var address = $"http://{IPAddress.Loopback}:{TestPort.Next()}/";
		var options = new HttpIoProcessorOptions { Binding = address, PublicBaseUrl = address };
		var optionSource = Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options);
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		var monitor = new CapturingTaskMonitor();
		using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
		using var host = new LoopbackHttpHost(optionSource)
						 {
							 Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
							 HttpController = new HttpController(optionSource)
											  { Logger = Mock.Of<ILogger<HttpController>>(), ExternalEventDispatcher = dispatcher.Object, HttpClientFactory = () => new HttpClient() },
							 DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor,
							 LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
						 };
		IIoProcessorHost processorHost = host;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await processorHost.Start();

		try
		{
			await host.Started.Task.WaitAsync(timeout.Token);
			using var response = await client.PostAsync(address + "session/receiver", content: null, timeout.Token);
			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
		}
		finally
		{
			// The listener can stop before an accepted response reaches the client.
			await processorHost.Stop();
		}

		await monitor.LastTask!.WaitAsync(timeout.Token);
		Assert.IsFalse(host.IsListening);
		dispatcher.Verify(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	/// <summary>A client that never finishes its request must not keep the listener, and so the port, open.</summary>
	[TestMethod]
	public async Task HttpIoProcessorHost_StoppedWhileItReadsABody_StopsItsListener()
	{
		var port = TestPort.Next();
		var address = $"http://{IPAddress.Loopback}:{port}/";
		var options = new HttpIoProcessorOptions { Binding = address, PublicBaseUrl = address };
		var monitor = new CapturingTaskMonitor();
		using var client = new TcpClient();
		using var host = new LoopbackHttpHost(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
						 {
							 Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
							 HttpController = new HttpController(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
											  {
												  Logger = Mock.Of<ILogger<HttpController>>(),
												  ExternalEventDispatcher = Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>(), HttpClientFactory = () => new HttpClient()
											  },
							 DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor,
							 LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
						 };
		IIoProcessorHost processorHost = host;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await processorHost.Start();
		await host.Started.Task.WaitAsync(timeout.Token);

		await client.ConnectAsync(IPAddress.Loopback, port);
		var request = Encoding.ASCII.GetBytes(
			$"POST /session/receiver HTTP/1.1\r\nHost: {IPAddress.Loopback}:{port}\r\nContent-Type: text/plain\r\nContent-Length: 10\r\nExpect: 100-continue\r\n\r\n");
		await client.GetStream().WriteAsync(request, offset: 0, request.Length, timeout.Token);

		// The server asks for the body when it begins to read it; the client sends none.
		using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
		Assert.AreEqual(expected: "HTTP/1.1 100 Continue", await reader.ReadLineAsync().WaitAsync(timeout.Token));

		await processorHost.Stop();

		await monitor.LastTask!.WaitAsync(timeout.Token);
		Assert.IsFalse(host.IsListening);
	}

	/// <summary>
	///     A listener that failed to start (its address taken) is closed by <see cref="HttpListener" /> itself; disposing
	///     the host must not call <c>Stop</c> on it (that threw <see cref="ObjectDisposedException" />; seen in the Xtx
	///     suite, where an application whose free port was taken by a parallel test failed its disposal with it).
	/// </summary>
	[TestMethod]
	public void HttpIoProcessorHost_ListenerThatFailedToStart_IsDisposedWithoutError()
	{
		var port = TestPort.Next();
		var address = $"http://{IPAddress.Loopback}:{port}/";

		// A socket and no HttpListener: outside of Windows two listeners of one process share an address.
		using var taken = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
		taken.Bind(new IPEndPoint(IPAddress.Loopback, port));
		taken.Listen(1);

		var options = new HttpIoProcessorOptions { Binding = address };
		var host = new StartableHttpHost(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
				   {
					   Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
					   HttpController = CreateHttpController(new CapturingHttpMessageHandler()),
					   DisposeTokenBase = new DisposeToken(CancellationToken.None),
					   TaskMonitorBase = new CapturingTaskMonitor(),
					   LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
				   };

		Assert.ThrowsExactly<HttpListenerException>(host.TryStart);

		host.Dispose();
	}

	[TestMethod]
	public async Task IoProcessorHostStartsOnceStopsAndCanRestartWithFreshToken()
	{
		using var disposeToken = new DisposingToken();
		var monitor = new CapturingTaskMonitor();
		var host = new TestIoProcessorHost
				   {
					   DisposeTokenBase = new DisposeToken(disposeToken.Token),
					   TaskMonitorBase = monitor
				   };
		IIoProcessorHost ioProcessorHost = host;

		Assert.IsTrue(host.CurrentToken.IsCancellationRequested);
		await ioProcessorHost.Stop();
		await ioProcessorHost.Start();
		await monitor.LastTask!;
		var firstToken = host.ObservedTokens.Single();
		Assert.IsFalse(firstToken.IsCancellationRequested);
		await ioProcessorHost.Start();
		Assert.AreEqual(expected: 1, host.BackgroundCount);

		await ioProcessorHost.Stop();
		Assert.IsTrue(firstToken.IsCancellationRequested);
		Assert.IsTrue(host.CurrentToken.IsCancellationRequested);
		await ioProcessorHost.Start();
		await monitor.LastTask!;
		Assert.AreEqual(expected: 2, host.BackgroundCount);
		Assert.AreNotEqual(firstToken, host.ObservedTokens[1]);
		await ioProcessorHost.Stop();
	}

	[TestMethod]
	public async Task ResilientHostLogsFailureRetriesAndReturnsAfterSuccess()
	{
		using var disposeToken = new DisposingToken();
		var monitor = new CapturingTaskMonitor();
		var log = new RecordingLog();
		var host = new TestResilientHost(failuresBeforeSuccess: 1)
				   {
					   DisposeTokenBase = new DisposeToken(disposeToken.Token),
					   TaskMonitorBase = monitor,
					   LoggerBase = log.CreateLogger<ResilientIoProcessorHostBase>()
				   };

		await ((IIoProcessorHost)host).Start();
		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));
		await monitor.LastTask!.WaitAsync(cts.Token);

		Assert.AreEqual(expected: 2, host.AttemptCount);
		var failure = log.Single(13001);

		Assert.AreEqual(Level.Error, failure.Level);
		Assert.AreEqual(expected: "InvalidOperationException", failure.ExceptionType);
		Assert.Contains(substring: "Attempt: [1]", failure.Message!);
		Assert.Contains(substring: "Host: [TestResilientHost]", failure.Message!);
		await ((IIoProcessorHost)host).Stop();
	}

	[TestMethod]
	public async Task ResilientHostTreatsOwnedCancellationAsNormalShutdown()
	{
		using var disposeToken = new DisposingToken();
		var monitor = new CapturingTaskMonitor();
		var logger = new Mock<ILogger<ResilientIoProcessorHostBase>>();
		var host = new TestResilientHost(failuresBeforeSuccess: -1)
				   {
					   DisposeTokenBase = new DisposeToken(disposeToken.Token),
					   TaskMonitorBase = monitor,
					   LoggerBase = logger.Object
				   };

		var cts = new CancellationTokenSource();
		cts.CancelAfter(TimeSpan.FromSeconds(10));

		await ((IIoProcessorHost)host).Start();
		await host.Entered.Task.WaitAsync(cts.Token);
		await ((IIoProcessorHost)host).Stop();
		await monitor.LastTask!.WaitAsync(cts.Token);

		logger.Verify(static l => l.Write(Level.Error, It.IsAny<int>(), It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
	}

	[TestMethod]
	public async Task HttpIoProcessorBuildsTargetsAndRoutesLocalAndRemoteEvents()
	{
		var handler = new CapturingHttpMessageHandler();
		var controller = CreateHttpController(handler);
		var internalDispatcher = new Mock<IInternalEventDispatcher<HttpIoProcessor>>();
		var sessionId = SessionId.FromString("session");
		var processor = CreateHttpIoProcessor(controller, internalDispatcher.Object, invokeId: null, sessionId);
		IIoProcessor ioProcessor = processor;
		IEventRouter router = processor;

		Assert.AreEqual(new FullUri("https://localhost:8443/root/session/session"), ioProcessor.Target);
		Assert.IsTrue(router.CanHandle(new FullUri("http")));
		Assert.IsTrue(router.CanHandle(new FullUri("http://www.w3.org/TR/scxml/#BasicHTTPEventProcessor")));

		var localEvent = CreateRouterEvent(controller.ToSessionTarget(SessionId.FromString("target")), sessionId);
		await router.Dispatch(localEvent, CancellationToken.None);
		internalDispatcher.Verify(d => d.Dispatch(It.Is<SessionId>(id => id.Value == "target"), localEvent, CancellationToken.None), Times.Once);

		var remoteEvent = CreateRouterEvent(new FullUri("https://remote.test/events"), sessionId, name: "remote.event", new DataModelValue("payload"));
		await router.Dispatch(remoteEvent, CancellationToken.None);
		Assert.AreEqual(new Uri("https://remote.test/events?_scxmleventname=remote.event"), handler.RequestUri);
		Assert.AreEqual(expected: "payload", handler.Content);
		Assert.AreEqual(expected: "https://localhost:8443/root/session/session", handler.Origin);

		var invokeProcessor = CreateHttpIoProcessor(controller, internalDispatcher.Object, InvokeId.FromString("invoke"), sessionId);
		Assert.AreEqual(new FullUri("https://localhost:8443/root/invoke/invoke"), ((IIoProcessor)invokeProcessor).Target);
	}

	[TestMethod]
	public async Task HttpIoProcessorBuildsTargetsAndRoutesLocalAndUnnamedRemoteEvents()
	{
		var handler = new CapturingHttpMessageHandler();
		var controller = CreateHttpController(handler);
		var internalDispatcher = new Mock<IInternalEventDispatcher<HttpIoProcessor>>();
		var sessionId = SessionId.FromString("session");
		var processor = CreateHttpIoProcessor(controller, internalDispatcher.Object, invokeId: null, sessionId);
		IIoProcessor ioProcessor = processor;
		IEventRouter router = processor;

		Assert.AreEqual(new FullUri("https://localhost:8443/root/session/session"), ioProcessor.Target);
		Assert.IsTrue(router.CanHandle(new FullUri("http")));
		Assert.IsTrue(router.CanHandle(new FullUri("http://www.w3.org/TR/scxml/#BasicHTTPEventProcessor")));

		var localEvent = CreateRouterEvent(controller.ToSessionTarget(SessionId.FromString("target")), sessionId);
		await router.Dispatch(localEvent, CancellationToken.None);
		internalDispatcher.Verify(d => d.Dispatch(It.Is<SessionId>(id => id.Value == "target"), localEvent, CancellationToken.None), Times.Once);

		var remoteEvent = CreateRouterEvent(new FullUri("https://remote.test/events"), sessionId, data: new DataModelValue("payload"));
		await router.Dispatch(remoteEvent, CancellationToken.None);
		Assert.AreEqual(new Uri("https://remote.test/events"), handler.RequestUri);
		Assert.AreEqual(expected: "payload", handler.Content);
		Assert.AreEqual(expected: "https://localhost:8443/root/session/session", handler.Origin);

		var invokeProcessor = CreateHttpIoProcessor(controller, internalDispatcher.Object, InvokeId.FromString("invoke"), sessionId);
		Assert.AreEqual(new FullUri("https://localhost:8443/root/invoke/invoke"), ((IIoProcessor)invokeProcessor).Target);
	}

	[TestMethod]
	public async Task HttpIoProcessorRejectsEventsWithoutTarget()
	{
		var processor = CreateHttpIoProcessor(
			CreateHttpController(new CapturingHttpMessageHandler()), Mock.Of<IInternalEventDispatcher<HttpIoProcessor>>(), invokeId: null, SessionId.FromString("session"));
		IEventRouter router = processor;

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await router.Dispatch(CreateRouterEvent(target: null, SessionId.FromString("session")), CancellationToken.None));
	}

	[TestMethod]
	public async Task HttpControllerMatchesTargetsSerializesContentAndAddsRoutingHeaders()
	{
		var handler = new CapturingHttpMessageHandler();
		var controller = CreateHttpController(handler);
		var sessionId = SessionId.FromString("sender");

		Assert.IsTrue(controller.TryMatchTarget(controller.ToSessionTarget(SessionId.FromString("target")), out var targetSession));
		Assert.IsInstanceOfType<SessionId>(targetSession);
		Assert.AreEqual(expected: "target", targetSession.Value);
		Assert.IsTrue(controller.TryMatchTarget(controller.ToInvokeTarget(InvokeId.FromString("invoke")), out var targetInvoke));
		Assert.IsInstanceOfType<InvokeId>(targetInvoke);
		Assert.IsFalse(controller.TryMatchTarget(new Uri("http://localhost:8443/root/session/target"), out _));
		Assert.IsFalse(controller.TryMatchTarget(new Uri("https://other.test:8443/root/session/target"), out _));
		Assert.IsFalse(controller.TryMatchTarget(new Uri("https://localhost:9443/root/session/target"), out _));
		Assert.IsFalse(controller.TryMatchTarget(new Uri("https://localhost:8443/other/session/target"), out _));
		Assert.IsFalse(controller.TryMatchTarget(new Uri("https://localhost:8443/root/unknown/target"), out _));
		Assert.IsFalse(controller.TryMatchTarget(new Uri("https://localhost:8443/root/session"), out _));

		var data = new DataModelList { { "key", "value" } };
		var formEvent = CreateRouterEvent(
			new FullUri("https://remote.test/form"),
			sessionId,
			name: "form.event",
			data,
			SendId.FromString("send-00000001"),
			InvokeId.FromString("source"));
		await controller.SendEvent(formEvent.Target!, formEvent, CancellationToken.None);

		Assert.AreEqual(expected: "_scxmleventname=form.event&key=value", handler.Content);
		Assert.AreEqual(expected: "application/x-www-form-urlencoded", handler.ContentType);
		Assert.AreEqual(expected: "send-00000001", handler.SendId);
		Assert.AreEqual(expected: "source", handler.InvokeId);
	}

	[TestMethod]
	public async Task HttpControllerCoversEmptyScalarXmlOversizeAndFailedResponsePaths()
	{
		var handler = new CapturingHttpMessageHandler();
		var controller = CreateHttpController(handler);
		var sender = InvokeId.FromString("sender");
		await controller.SendEvent(new FullUri("https://remote.test/empty"), CreateRouterEvent(new FullUri("https://remote.test/empty"), sender), CancellationToken.None);
		Assert.IsNull(handler.Content);

		await controller.SendEvent(
			new FullUri("https://remote.test/number"), CreateRouterEvent(new FullUri("https://remote.test/number"), sender, data: new DataModelValue(42)), CancellationToken.None);
		Assert.AreEqual(expected: "text/xml", handler.ContentType);
		Assert.IsNotNull(handler.Content);

		var list = new DataModelList { new DataModelValue("item") };
		await controller.SendEvent(new FullUri("https://remote.test/list"), CreateRouterEvent(new FullUri("https://remote.test/list"), sender, data: list), CancellationToken.None);
		Assert.AreEqual(expected: "text/xml", handler.ContentType);

		var limited = CreateHttpController(new CapturingHttpMessageHandler(), maxMessageSize: 2);
		await Assert.ThrowsExactlyAsync<HttpRequestException>([ExcludeFromCodeCoverage] async () =>
																  await limited.SendEvent(
																	  new FullUri("https://remote.test/large"),
																	  CreateRouterEvent(new FullUri("https://remote.test/large"), sender, data: new DataModelValue("payload")),
																	  CancellationToken.None));

		var failed = CreateHttpController(new CapturingHttpMessageHandler(HttpStatusCode.BadRequest));
		await Assert.ThrowsExactlyAsync<HttpRequestException>([ExcludeFromCodeCoverage] async () =>
																  await failed.SendEvent(
																	  new FullUri("https://remote.test/failure"), CreateRouterEvent(new FullUri("https://remote.test/failure"), sender),
																	  CancellationToken.None));
	}

	[TestMethod]
	public async Task HttpControllerCoversEmptyScalarXmlCurrentOversizeAndFailedResponsePaths()
	{
		var handler = new CapturingHttpMessageHandler();
		var controller = CreateHttpController(handler);
		var sender = InvokeId.FromString("sender");
		await controller.SendEvent(new FullUri("https://remote.test/empty"), CreateRouterEvent(new FullUri("https://remote.test/empty"), sender), CancellationToken.None);
		Assert.IsNull(handler.Content);

		await controller.SendEvent(
			new FullUri("https://remote.test/number"), CreateRouterEvent(new FullUri("https://remote.test/number"), sender, data: new DataModelValue(42)), CancellationToken.None);
		Assert.AreEqual(expected: "text/xml", handler.ContentType);
		Assert.IsNotNull(handler.Content);

		var list = new DataModelList { new DataModelValue("item") };
		await controller.SendEvent(new FullUri("https://remote.test/list"), CreateRouterEvent(new FullUri("https://remote.test/list"), sender, data: list), CancellationToken.None);
		Assert.AreEqual(expected: "text/xml", handler.ContentType);

		var limited = CreateHttpController(new CapturingHttpMessageHandler(), maxMessageSize: 2);
		await Assert.ThrowsExactlyAsync<HttpRequestException>([ExcludeFromCodeCoverage] async () =>
																  await limited.SendEvent(
																	  new FullUri("https://remote.test/large"),
																	  CreateRouterEvent(new FullUri("https://remote.test/large"), sender, data: new DataModelValue("payload")),
																	  CancellationToken.None));

		var failed = CreateHttpController(new CapturingHttpMessageHandler(HttpStatusCode.BadRequest));
		await Assert.ThrowsExactlyAsync<HttpRequestException>([ExcludeFromCodeCoverage] async () =>
																  await failed.SendEvent(
																	  new FullUri("https://remote.test/failure"), CreateRouterEvent(new FullUri("https://remote.test/failure"), sender),
																	  CancellationToken.None));
	}

	[TestMethod]
	public void NamedPipeControllerCreatesAndParsesLocalRemoteAndInvalidTargets()
	{
		var controller = CreateNamedPipeController(name: "machine", host: "localhost");
		Assert.IsTrue(controller.IsNamedPipeIoProcessorEnabled);
		Assert.IsTrue(controller.TryParseTarget(controller.ToSessionTarget(SessionId.FromString("session")), out var localHost, out var localName, out var session));
		Assert.IsNull(localHost);
		Assert.IsNull(localName);
		Assert.IsInstanceOfType<SessionId>(session);
		Assert.IsTrue(controller.TryParseTarget(controller.ToInvokeTarget(InvokeId.FromString("invoke")), out _, out _, out var invoke));
		Assert.IsInstanceOfType<InvokeId>(invoke);

		Assert.IsTrue(controller.TryParseTarget(new FullUri("net.pipe://remote.example/other/#_session_remote"), out var remoteHost, out var remoteName, out var remoteSession));
		Assert.AreEqual(expected: "remote.example", remoteHost);
		Assert.AreEqual(expected: "other", remoteName);
		Assert.AreEqual(expected: "remote", remoteSession.Value);

		Assert.IsFalse(controller.TryParseTarget(new FullUri("https://localhost/machine/#_session_value"), out _, out _, out _));
		Assert.IsFalse(controller.TryParseTarget(new FullUri("net.pipe://localhost/#_session_value"), out _, out _, out _));
		Assert.IsFalse(controller.TryParseTarget(new FullUri("net.pipe://localhost/machine/#_unknown_value"), out _, out _, out _));
		Assert.IsFalse(CreateNamedPipeController(name: null).IsNamedPipeIoProcessorEnabled);
	}

	[TestMethod]
	public async Task NamedPipeControllerRoundTripsEventsAndReturnsConsumerFailures()
	{
		var log = new RecordingLog();
		var controller = CreateNamedPipeController("machine" + Guid.NewGuid().ToString("N"), logger: log.CreateLogger<NamedPipeController>());
		var targetId = SessionId.FromString("target");
		var incomingEvent = new IncomingEvent { Type = EventType.External, Name = (EventName)"event", Data = new DataModelValue("payload") };
		NamedPipeEventMessage? received = null;
		var server = Serve(message =>
						   {
							   received = message;

							   return ValueTask.CompletedTask;
						   });
		await controller.SendEvent(host: null, name: null, targetId, incomingEvent, CancellationToken.None);
		await server;
		Assert.IsNotNull(received);
		Assert.AreEqual(targetId, received.TargetServiceId);
		Assert.AreEqual(expected: "event", received.Name.ToString());
		Assert.AreEqual(expected: "payload", received.Data.AsString());

		// The failure of the consumer goes to the client and into the log; the loop of the host goes on with the next client.
		var failedServer = Serve(static _ => ValueTask.FromException(new InvalidOperationException("consumer failure")));
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await controller.SendEvent(host: null, name: null, targetId, incomingEvent, CancellationToken.None));
		await failedServer;

		var failure = log.Single(13302);

		Assert.AreEqual(Level.Error, failure.Level);
		Assert.AreEqual(expected: "InvalidOperationException", failure.ExceptionType);
		Assert.DoesNotContain(substring: "payload", failure.Message!);

		return;

		async Task Serve(Func<NamedPipeEventMessage, ValueTask> processEvent) =>
			await controller.ReceiveAndProcessEvent(await controller.WaitForClient(CancellationToken.None), processEvent, CancellationToken.None);
	}

	/// <summary>A state machine that moves: the host the sender is redirected to does not have it either.</summary>
	[TestMethod]
	public async Task NamedPipeControllerFollowsOneRedirectAndRefusesTheSecond()
	{
		var log = new RecordingLog();
		var firstName = "first" + Guid.NewGuid().ToString("N");
		var secondName = "second" + Guid.NewGuid().ToString("N");
		var first = CreateNamedPipeController(firstName, logger: log.CreateLogger<NamedPipeController>());
		var second = CreateNamedPipeController(secondName, logger: log.CreateLogger<NamedPipeController>());
		var servers = Task.WhenAll(ServeRedirect(first, $"net.pipe://localhost/{secondName}/"), ServeRedirect(second, $"net.pipe://localhost/{firstName}/"));

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await first.SendEvent(
																	host: null, name: null, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External }, CancellationToken.None));
		await servers;

		// No failure of the hosts: each one told the sender where to go.
		Assert.AreEqual(expected: 2, log.Entries.Count(static entry => entry.EventId == 13304 && entry.Level == Level.Info));
		Assert.IsFalse(log.Has(13302));
	}

	[TestMethod]
	public async Task NamedPipeControllerRefusesARedirectToAnAddressWithoutAPipe()
	{
		var controller = CreateNamedPipeController("machine" + Guid.NewGuid().ToString("N"));
		var server = ServeRedirect(controller, hostUri: "net.pipe://localhost/");

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await controller.SendEvent(
																	host: null, name: null, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External }, CancellationToken.None));
		await server;
	}

	/// <summary>The host that has the state machine takes no event over a pipe: the sender gets a failure.</summary>
	[TestMethod]
	public async Task NamedPipeControllerDoesNotRedirectToAnotherTransport()
	{
		var log = new RecordingLog();
		var controller = CreateNamedPipeController("machine" + Guid.NewGuid().ToString("N"), logger: log.CreateLogger<NamedPipeController>());
		var server = ServeRedirect(controller, hostUri: "http://other.example/");

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await controller.SendEvent(
																	host: null, name: null, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External }, CancellationToken.None));
		await server;

		Assert.AreEqual(expected: "StateMachineInAnotherHostException", log.Single(13302).ExceptionType);
	}

	/// <summary>This process was started in place of one that is gone, and the directory still names that one.</summary>
	[TestMethod]
	public void NamedPipeControllerKnowsItsOwnAddressFromThatOfAnotherHost()
	{
		var controller = CreateNamedPipeController(name: "machine", host: "server");
		var other = new Uri("net.pipe://server/other/");

		Assert.IsNull(controller.GetAnotherHostUri(InHost("net.pipe://server/machine/")));
		Assert.IsNull(controller.GetAnotherHostUri(InHost("net.pipe://localhost/Machine/")));
		Assert.IsNull(controller.GetAnotherHostUri(InHost("http://server/machine/")));
		Assert.AreEqual(other, controller.GetAnotherHostUri(InHost(other.AbsoluteUri)));

		static StateMachineInAnotherHostException InHost(string hostUri) => new(message: "in another host", [new Uri(hostUri)]);
	}

	private static async Task ServeRedirect(NamedPipeController controller, string hostUri) =>
		await controller.ReceiveAndProcessEvent(
			await controller.WaitForClient(CancellationToken.None), _ => throw new StateMachineInAnotherHostException(message: "in another host", [new Uri(hostUri)]), CancellationToken.None);

	[TestMethod]
	public async Task NamedPipeIoProcessorRoutesLocalTargetsAndRejectsInvalidEvents()
	{
		var controller = CreateNamedPipeController(name: "machine", host: "localhost");
		var internalDispatcher = new Mock<IInternalEventDispatcher<NamedPipeIoProcessor>>();
		var sessionId = SessionId.FromString("session");
		var processor = new NamedPipeIoProcessor
						{
							SecurityContextBase = SecurityContext.FullAccess,
							NamedPipeController = controller,
							InternalEventDispatcher = internalDispatcher.Object,
							InvokeIdBase = null,
							SessionIdBase = Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId)
						};
		IEventRouter router = processor;
		Assert.AreEqual(controller.ToSessionTarget(sessionId), ((IIoProcessor)processor).Target);
		Assert.IsTrue(router.CanHandle(new FullUri("net.pipe")));
		var invokeId = InvokeId.FromString("source-invoke");
		var invokedProcessor = new NamedPipeIoProcessor
							   {
								   SecurityContextBase = SecurityContext.FullAccess,
								   NamedPipeController = controller,
								   InternalEventDispatcher = internalDispatcher.Object,
								   InvokeIdBase = Mock.Of<IExternalServiceInvokeId>(source => source.InvokeId == invokeId),
								   SessionIdBase = Mock.Of<IStateMachineSessionId>(source => source.SessionId == sessionId)
							   };
		Assert.AreEqual(controller.ToInvokeTarget(invokeId), ((IIoProcessor)invokedProcessor).Target);

		var localEvent = CreateRouterEvent(controller.ToInvokeTarget(InvokeId.FromString("target")), sessionId);
		await router.Dispatch(localEvent, CancellationToken.None);
		internalDispatcher.Verify(d => d.Dispatch(It.Is<InvokeId>(id => id.Value == "target"), localEvent, CancellationToken.None), Times.Once);

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await router.Dispatch(CreateRouterEvent(target: null, sessionId), CancellationToken.None));
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () =>
																await router.Dispatch(CreateRouterEvent(new FullUri("https://invalid.test/"), sessionId), CancellationToken.None));
	}

	[TestMethod]
	public async Task NamedPipeIoProcessorRefusesAnotherProcessWithoutThePermissionButNotItsOwn()
	{
		var controller = CreateNamedPipeController(name: "machine", host: "localhost");
		var sessionId = SessionId.FromString("session");
		IEventRouter router = new NamedPipeIoProcessor
							  {
								  SecurityContextBase = SecurityContext.Restricted,
								  NamedPipeController = controller,
								  InternalEventDispatcher = Mock.Of<IInternalEventDispatcher<NamedPipeIoProcessor>>(),
								  InvokeIdBase = null,
								  SessionIdBase = Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId)
							  };

		var otherProcess = CreateNamedPipeController(name: "other", host: "localhost").ToSessionTarget(sessionId);

		await Assert.ThrowsExactlyAsync<StateMachineSecurityException>([ExcludeFromCodeCoverage] async () =>
																		   await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == otherProcess), CancellationToken.None));

		var ownProcess = controller.ToSessionTarget(sessionId);
		var routerEvent = await router.GetRouterEvent(Mock.Of<IOutgoingEvent>(e => e.Target == ownProcess), CancellationToken.None);

		Assert.AreEqual(ownProcess, routerEvent.Target);
	}

	[TestMethod]
	[DataRow("http://localhost:54321/")]
	[DataRow("http://localhost:54321")]
	public async Task HttpIoProcessorHostConfiguresPrefixRunsCancelledLoopAndDisposesListener(string binding)
	{
		var options = new HttpIoProcessorOptions { Binding = binding };
		var host = new TestHttpIoProcessorHost(Mock.Of<IOptions<HttpIoProcessorOptions>>(o => o.Value == options))
				   {
					   Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
					   HttpController = CreateHttpController(new CapturingHttpMessageHandler()),
					   DisposeTokenBase = new DisposeToken(CancellationToken.None),
					   TaskMonitorBase = new CapturingTaskMonitor(),
					   LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
				   };

		Assert.AreEqual(expected: "http://localhost:54321/", host.Prefix);
		await host.RunProtected();
		Assert.AreEqual(expected: 1, host.StartListenerCount);
		Assert.AreEqual(expected: 1, host.StopListenerCount);
		host.Dispose();
		Assert.AreEqual(expected: 2, host.StopListenerCount);
	}

	[TestMethod]
	public async Task NamedPipeIoProcessorHostReturnsForDisabledAndAlreadyCancelledEnabledControllers()
	{
		var disabled = CreateNamedPipeHost(name: null);
		var enabled = CreateNamedPipeHost(name: "machine");

		await disabled.RunProtected();
		await enabled.RunProtected();

		Assert.AreEqual(expected: 0, disabled.ExternalDispatchCount);
		Assert.AreEqual(expected: 0, enabled.ExternalDispatchCount);
	}

	private static HttpController CreateHttpController(CapturingHttpMessageHandler handler, long maxMessageSize = 0)
	{
		var options = new HttpIoProcessorOptions
					  {
						  PublicBaseUrl = "https://localhost:8443/root/",
						  MaxMessageSize = maxMessageSize,
						  Timeout = TimeSpan.FromSeconds(10)
					  };

		return new HttpController(Mock.Of<IOptions<HttpIoProcessorOptions>>(o => o.Value == options))
			   {
				   Logger = Mock.Of<ILogger<HttpController>>(),
				   ExternalEventDispatcher = Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>(),
				   HttpClientFactory = () => new HttpClient(handler, disposeHandler: false)
			   };
	}

	private static HttpIoProcessor CreateHttpIoProcessor(HttpController controller,
														 IInternalEventDispatcher<HttpIoProcessor> dispatcher,
														 InvokeId? invokeId,
														 SessionId sessionId) =>
		new()
		{
			SecurityContextBase = SecurityContext.FullAccess,
			HttpController = controller,
			InternalEventDispatcher = dispatcher,
			InvokeIdBase = invokeId is null ? null : Mock.Of<IExternalServiceInvokeId>(i => i.InvokeId == invokeId),
			SessionIdBase = Mock.Of<IStateMachineSessionId>(s => s.SessionId == sessionId)
		};

	private static NamedPipeController CreateNamedPipeController(string? name, string host = ".", ILogger<NamedPipeController>? logger = null)
	{
		var options = new NamedPipeIoProcessorOptions { Name = name, Timeout = TimeSpan.FromSeconds(10) };

		if (host != ".")
		{
			options.Host = host;
		}

		return new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(o => o.Value == options)) { Logger = logger ?? Mock.Of<ILogger<NamedPipeController>>() };
	}

	private static TestNamedPipeIoProcessorHost CreateNamedPipeHost(string? name)
	{
		var externalDispatcher = new Mock<IExternalEventDispatcher<NamedPipeIoProcessorHost>>();

		return new TestNamedPipeIoProcessorHost(externalDispatcher)
			   {
				   Logger = Mock.Of<ILogger<NamedPipeIoProcessorHost>>(),
				   Options = Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(o => o.Value == new NamedPipeIoProcessorOptions { Name = name }),
				   NamedPipeController = CreateNamedPipeController(name),
				   ExternalEventDispatcher = externalDispatcher.Object,
				   DisposeTokenBase = new DisposeToken(CancellationToken.None),
				   TaskMonitorBase = new CapturingTaskMonitor(),
				   LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
			   };
	}

	private static IRouterEvent CreateRouterEvent(FullUri? target,
												  ServiceId sender,
												  string? name = null,
												  DataModelValue data = default,
												  SendId? sendId = null,
												  InvokeId? invokeId = null)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.Target).Returns(target);
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(sender);
		routerEvent.SetupGet(static e => e.Name).Returns(name is null ? default : (EventName)name);
		routerEvent.SetupGet(static e => e.Data).Returns(data);
		routerEvent.SetupGet(static e => e.SendId).Returns(sendId);
		routerEvent.SetupGet(static e => e.InvokeId).Returns(invokeId);

		return routerEvent.Object;
	}

	[SuppressMessage(category: "ReSharper", checkId: "RedundantOverriddenMember")]
	private sealed class TestIoProcessorHost : IoProcessorHostBase
	{
		public int BackgroundCount { get; private set; }

		public List<CancellationToken> ObservedTokens { get; } = [];

		public CancellationToken CurrentToken => Token;

		protected override ValueTask Start() => base.Start();

		protected override ValueTask Stop() => base.Stop();

		protected override Task StartNewBackgroundProcess() => BackgroundProcess();

		protected override Task BackgroundProcess()
		{
			BackgroundCount++;
			ObservedTokens.Add(Token);

			return Task.CompletedTask;
		}
	}

	private sealed class TestResilientHost(int failuresBeforeSuccess) : ResilientIoProcessorHostBase
	{
		public int AttemptCount { get; private set; }

		public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		protected override async Task ProtectedBackgroundProcess()
		{
			AttemptCount++;
			Entered.TrySetResult();

			if (failuresBeforeSuccess < 0)
			{
				await Task.Delay(Timeout.InfiniteTimeSpan, Token);
			}

			if (AttemptCount <= failuresBeforeSuccess)
			{
				throw new InvalidOperationException("retry");
			}
		}
	}

	private sealed class StartableHttpHost(IOptions<HttpIoProcessorOptions> options) : HttpIoProcessorHost(options)
	{
		public void TryStart() => StartListener();
	}

	private sealed class TestHttpIoProcessorHost(IOptions<HttpIoProcessorOptions> options) : HttpIoProcessorHost(options)
	{
		public string Prefix => Listener.Prefixes.Single();

		public int StartListenerCount { get; private set; }

		public int StopListenerCount { get; private set; }

		public Task RunProtected() => ProtectedBackgroundProcess();

		protected override void StartListener() => StartListenerCount++;

		protected override void StopListener() => StopListenerCount++;
	}

	private sealed class TestNamedPipeIoProcessorHost(Mock<IExternalEventDispatcher<NamedPipeIoProcessorHost>> externalDispatcher) : NamedPipeIoProcessorHost
	{
		public int ExternalDispatchCount => externalDispatcher.Invocations.Count;

		public Task RunProtected() => ProtectedBackgroundProcess();
	}

	private sealed class CapturingTaskMonitor : ITaskMonitor
	{
		public Task? LastTask { get; private set; }

	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) => LastTask = task;

		public void Forget(ValueTask valueTask, string? operation) => LastTask = valueTask.AsTask();

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) => LastTask = valueTask.AsTask();

	#endregion
	}

	private sealed class CapturingHttpMessageHandler(HttpStatusCode statusCode = HttpStatusCode.OK) : HttpMessageHandler
	{
		public Uri? RequestUri { get; private set; }

		public string? Content { get; private set; }

		public string? ContentType { get; private set; }

		public string? Origin { get; private set; }

		public string? SendId { get; private set; }

		public string? InvokeId { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			RequestUri = request.RequestUri;
			Content = request.Content is null
				? null
#if NET5_0_OR_GREATER
				: await request.Content.ReadAsStringAsync(cancellationToken);
#else
				: await request.Content.ReadAsStringAsync();
#endif
			ContentType = request.Content?.Headers.ContentType?.MediaType;
			Origin = request.Headers.TryGetValues(name: "Origin", out var origins) ? origins.Single() : null;
			SendId = request.Headers.TryGetValues(name: "SCXML-SendId", out var sendIds) ? sendIds.Single() : null;
			InvokeId = request.Headers.TryGetValues(name: "SCXML-InvokeId", out var invokeIds) ? invokeIds.Single() : null;

			return new HttpResponseMessage(statusCode);
		}
	}
}
