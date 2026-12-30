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

using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using Xtate.DataModel;
using Xtate.IoC.Options;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>
///     What the HTTP controller writes about the requests it refuses or fails to take: the cause, never the query,
///     headers or body.
/// </summary>
[TestClass]
public class HttpControllerRecordsTest
{
	private const int RequestAddressMismatchEventId = 13103;

	private const int RequestRefusedEventId = 13104;

	private const int RedirectedEventId = 13105;

	private const int MisdirectedEventId = 13106;

	private const int RefusedEventId = 13107;

	private const int ReceiveFailedEventId = 13108;

	private const int SendRefusedEventId = 13101;

	private const int EventSentEventId = 13102;

	private const string Secret = "SECRET-VALUE";

	[TestMethod]
	public async Task RequestForAnotherAddress_IsAWarningWithoutTheQuery()
	{
		var log = new RecordingLog();
		var controller = CreateController(log, Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>());

		var response = await controller.ReceiveEvent(CreateRequest($"http://other.example/scxml/session/receiver?token={Secret}"), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);

		var entry = log.Single(RequestAddressMismatchEventId);

		Assert.AreEqual(Level.Warning, entry.Level);
		Assert.Contains(substring: "http://other.example/scxml/session/receiver", entry.Message!);
		Assert.Contains(substring: "http://public.example/scxml/", entry.Message!);
		AssertNoSecret(log);
	}

	[TestMethod]
	public async Task RequestWithAnUnsupportedMediaType_IsAWarningWithTheMediaTypeOnly()
	{
		var log = new RecordingLog();
		var controller = CreateController(log, Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>());
		var headers = new NameValueCollection { ["Content-Type"] = $"application/octet-stream; boundary={Secret}", ["Authorization"] = Secret };

		var response = await controller.ReceiveEvent(CreateRequest(url: "http://public.example/scxml/session/receiver", headers, Secret), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.UnsupportedMediaType, response.StatusCode);

		var entry = log.Single(RequestRefusedEventId);

		Assert.AreEqual(Level.Warning, entry.Level);
		Assert.Contains(substring: "Status: [415]", entry.Message!);
		Assert.Contains(substring: "MediaType: [application/octet-stream]", entry.Message!);
		AssertNoSecret(log);
	}

	[TestMethod]
	public async Task FailureOfTheDispatch_IsAnErrorWithTheExceptionAndWithoutTheBody()
	{
		var log = new RecordingLog();
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(static value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new InvalidOperationException(message: "dispatch failed"));
		var controller = CreateController(log, dispatcher.Object);
		var headers = new NameValueCollection { ["Content-Type"] = "text/plain" };

		var response = await controller.ReceiveEvent(CreateRequest(url: "http://public.example/scxml/session/receiver?_scxmleventname=go", headers, Secret), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);

		var entry = log.Single(ReceiveFailedEventId);

		Assert.AreEqual(Level.Error, entry.Level);
		Assert.AreEqual(expected: "InvalidOperationException", entry.ExceptionType);
		Assert.Contains(substring: "TargetServiceId: [receiver]", entry.Message!);
		AssertNoSecret(log);
	}

	[TestMethod]
	public async Task FailureAfterTheServerIsStopped_IsOnlyADebugRecord()
	{
		var log = new RecordingLog();
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(static value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>())).Throws(new OperationCanceledException());
		var controller = CreateController(log, dispatcher.Object);
		using var cancellation = new CancellationTokenSource();
		await cancellation.CancelAsync();

		await controller.ReceiveEvent(CreateRequest("http://public.example/scxml/session/receiver"), cancellation.Token);

		Assert.AreEqual(Level.Debug, log.Single(ReceiveFailedEventId).Level);
	}

	[TestMethod]
	public async Task EventForAMachineInAnotherHost_IsRedirectedOrMisdirectedAndRecorded()
	{
		var log = new RecordingLog();
		var other = new Uri($"http://other.example:8080/scxml/?token={Secret}");
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.SetupSequence(static value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new StateMachineInAnotherHostException(message: "in another host", [other]))
				  .Throws(new StateMachineInAnotherHostException(message: "in another host"));
		var controller = CreateController(log, dispatcher.Object);

		await controller.ReceiveEvent(CreateRequest("http://public.example/scxml/session/receiver?_scxmleventname=go"), CancellationToken.None);
		await controller.ReceiveEvent(CreateRequest("http://public.example/scxml/session/receiver?_scxmleventname=go"), CancellationToken.None);

		var redirected = log.Single(RedirectedEventId);
		var misdirected = log.Single(MisdirectedEventId);

		Assert.AreEqual(Level.Info, redirected.Level);
		Assert.Contains(substring: "http://other.example:8080/scxml/", redirected.Message!);
		Assert.AreEqual(Level.Warning, misdirected.Level);
		Assert.Contains(substring: "EventName: [go]", misdirected.Message!);
		AssertNoSecret(log);
	}

	[TestMethod]
	public async Task EventThatIsNotTakenBecauseOfASuspend_IsInfo()
	{
		var log = new RecordingLog();
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(static value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>())).Throws(new EventRefusedException(message: "suspending"));
		var controller = CreateController(log, dispatcher.Object);

		var response = await controller.ReceiveEvent(CreateRequest("http://public.example/scxml/session/receiver?_scxmleventname=go"), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
		Assert.AreEqual(Level.Info, log.Single(RefusedEventId).Level);
	}

	[TestMethod]
	public async Task SentEvent_IsRecordedWithTheTargetWithoutQueryAndUserInfo()
	{
		var log = new RecordingLog();
		var options = new HttpIoProcessorOptions { PublicBaseUrl = "http://public.example/scxml/" };
		var controller = new HttpController(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
						 {
							 Logger = log.CreateLogger<HttpController>(),
							 ExternalEventDispatcher = Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>(),
							 HttpClientFactory = () => new HttpClient(new StatusHandler(HttpStatusCode.OK))
						 };

		await controller.SendEvent(new Uri($"http://user:{Secret}@target.example/scxml/session/receiver?token={Secret}"), CreateRouterEvent(), CancellationToken.None);

		var entry = log.Single(EventSentEventId);

		Assert.AreEqual(Level.Debug, entry.Level);
		Assert.Contains(substring: "http://target.example/scxml/session/receiver", entry.Message!);
		Assert.Contains(substring: "StatusCode: [200]", entry.Message!);
		AssertNoSecret(log);
	}

	[TestMethod]
	public async Task EventOverMaxMessageSize_IsRecordedWithoutItsData()
	{
		var log = new RecordingLog();
		var options = new HttpIoProcessorOptions { PublicBaseUrl = "http://public.example/scxml/", MaxMessageSize = 4 };
		var controller = new HttpController(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
						 {
							 Logger = log.CreateLogger<HttpController>(),
							 ExternalEventDispatcher = Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>(),
							 HttpClientFactory = () => new HttpClient(new StatusHandler(HttpStatusCode.OK))
						 };

		await Assert.ThrowsAsync<Exception>(async () => await controller.SendEvent(
												new Uri($"http://target.example/scxml/session/receiver?token={Secret}"), CreateRouterEvent(), CancellationToken.None));

		var entry = log.Single(SendRefusedEventId);

		Assert.AreEqual(Level.Debug, entry.Level);
		Assert.Contains(substring: "MaxMessageSize: [4]", entry.Message!);
		AssertNoSecret(log);
	}

	private static void AssertNoSecret(RecordingLog log)
	{
		foreach (var entry in log.Entries)
		{
			Assert.DoesNotContain(Secret, entry.Message!, $"Record {entry.EventId} holds data that must not be logged.");
		}
	}

	private static IRouterEvent CreateRouterEvent()
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(SessionId.FromString("sender"));
		routerEvent.SetupGet(static e => e.Name).Returns((EventName)"go");
		routerEvent.SetupGet(static e => e.Data).Returns(Secret);
		routerEvent.SetupGet(static e => e.SendId).Returns(SendId.FromString("send-id"));

		return routerEvent.Object;
	}

	private static HttpController CreateController(RecordingLog log, IExternalEventDispatcher<HttpIoProcessor> dispatcher)
	{
		var options = new HttpIoProcessorOptions { PublicBaseUrl = "http://public.example/scxml/" };

		return new HttpController(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
			   {
				   Logger = log.CreateLogger<HttpController>(),
				   ExternalEventDispatcher = dispatcher,
				   HttpClientFactory = () => new HttpClient()
			   };
	}

	private static HttpEventRequest CreateRequest(string url, NameValueCollection? headers = null, string? body = null) =>
		new()
		{
			Method = "POST",
			Url = new Uri(url),
			Headers = headers ?? [],
			Body = body is null ? null : new MemoryStream(Encoding.UTF8.GetBytes(body))
		};

	private sealed class StatusHandler(HttpStatusCode status) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(status));
	}
}
