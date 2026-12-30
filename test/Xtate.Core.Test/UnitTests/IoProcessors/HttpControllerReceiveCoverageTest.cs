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
using Xtate.IoC.Tools;
using Xtate.IoProcessors;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

[TestClass]
public class HttpControllerReceiveCoverageTest
{
	private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false });

	[TestMethod]
	[DataRow("empty", "POST")]
	[DataRow("text", "query.event")]
	[DataRow("form", "form.event")]
	[DataRow("form-query", "query.event")]
	[DataRow("json", "POST")]
	[DataRow("xml", "POST")]
	public async Task ReceiveDecodesPayloadAndRoutesMetadata(string kind, string expectedName)
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		IIncomingEvent? received = null;
		ServiceId? destination = null;
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Callback<ServiceId, IIncomingEvent, CancellationToken>((id, message, _) =>
																		  {
																			  destination = id;
																			  received = message;
																		  })
				  .Returns(default(ValueTask));
		await Exchange(kind, dispatcher.Object, HttpStatusCode.OK);
		Assert.IsNotNull(received);
		Assert.AreEqual(expectedName, received.Name.ToString());
		Assert.AreEqual(expected: "receiver", destination!.ToString());
		Assert.AreEqual(EventType.External, received.Type);
		Assert.AreEqual(expected: "http://sender.example/", received.Origin!.ToString());
		Assert.AreEqual(expected: "send-id", received.SendId!.ToString());
		Assert.AreEqual(expected: "invoke-id", received.InvokeId!.ToString());

		switch (kind)
		{
			case "empty": Assert.IsTrue(received.Data.IsUndefined); break;
			case "text":  Assert.AreEqual(expected: "hello", received.Data.AsString()); break;
			case "form":
			case "form-query": Assert.AreEqual(expected: "hello world", received.Data.AsList()["value"].AsString()); break;
			case "json": Assert.AreEqual(expected: "hello", received.Data.AsList()["value"].AsString()); break;
			case "xml":  Assert.IsFalse(received.Data.IsUndefined); break;
		}
	}

	[TestMethod]
	[DataRow("unsupported", HttpStatusCode.UnsupportedMediaType)]
	[DataRow("oversize", HttpStatusCode.RequestEntityTooLarge)]
	[DataRow("invalid-json", HttpStatusCode.InternalServerError)]
	[DataRow("invalid-target", HttpStatusCode.InternalServerError)]
	public async Task InvalidRequestsReturnErrorWithoutDispatch(string kind, HttpStatusCode status)
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>(MockBehavior.Strict);
		await Exchange(kind, dispatcher.Object, status);
		dispatcher.VerifyNoOtherCalls();
	}

	[TestMethod]
	public async Task DispatcherFailureReturnsServerError()
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new InvalidOperationException("dispatch failed"));
		await Exchange(kind: "empty", dispatcher.Object, HttpStatusCode.InternalServerError);
	}

	[TestMethod]
	public async Task StateMachineInAnotherHostReturnsMisdirectedRequest()
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new StateMachineInAnotherHostException("in another host"));
		await Exchange(kind: "empty", dispatcher.Object, (HttpStatusCode)421);
	}

	[TestMethod]
	public async Task StateMachineInKnownHostRedirectsToTheSameTargetThere()
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new StateMachineInAnotherHostException(message: "in another host", [new Uri("http://other.example:8080/scxml/")]));

		var location = await Exchange(kind: "text", dispatcher.Object, HttpStatusCode.TemporaryRedirect);

		Assert.AreEqual(expected: "http://other.example:8080/scxml/session/receiver?_scxmleventname=query.event", location?.AbsoluteUri);
	}

	/// <summary>This host was started in place of one that is gone, and the directory still names that one.</summary>
	[TestMethod]
	[DataRow("https://machines.example/app/", "https://machines.example/app/session/receiver")]
	[DataRow("https://machines.example/app", "https://machines.example/session/receiver")]
	public async Task StateMachineAtTheAddressOfThisHostReturnsServiceUnavailable(string publicBaseUrl, string target)
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		var exception = new StateMachineInAnotherHostException(message: "in another host", [new Uri(publicBaseUrl)]);
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>())).Throws(exception);
		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = publicBaseUrl }, dispatcher.Object);

		var response = await controller.ReceiveEvent(
			CreateTextRequest(target + "?_scxmleventname=order.paid", contentType: "text/plain", [0x61]), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
		Assert.IsNull(response.Location);
		Assert.IsNull(controller.GetTargetInAnotherHost(exception, new Uri(target)));
	}

	[TestMethod]
	public async Task RefusedEventReturnsServiceUnavailable()
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new EventRefusedException("refused"));
		await Exchange(kind: "empty", dispatcher.Object, HttpStatusCode.ServiceUnavailable);
	}

	[TestMethod]
	[DataRow("text/plain; charset=iso-8859-1")]
	[DataRow("text/plain; charset=\"iso-8859-1\"")]
	public async Task BodyIsReadInTheCharsetOfItsContentType(string contentType)
	{
		IIncomingEvent? received = null;
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Callback<ServiceId, IIncomingEvent, CancellationToken>((_, message, _) => received = message)
				  .Returns(default(ValueTask));

		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = "http://localhost/" }, dispatcher.Object);

		var response = await controller.ReceiveEvent(CreateTextRequest(url: "http://localhost/session/receiver", contentType, [0x63, 0xE9]), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
		Assert.AreEqual(expected: "c\u00E9", received!.Data.AsString());
	}

	[TestMethod]
	public async Task ContentLengthInTheQueryDoesNotLimitTheBody()
	{
		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = "http://localhost/" }, Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>());

		var response = await controller.ReceiveEvent(CreateTextRequest(url: "http://localhost/session/receiver?Content-Length=10", contentType: "text/plain", [0x61]), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
	}

	[TestMethod]
	public async Task FailingLogDoesNotChangeTheAnswerToARefusedEvent()
	{
		var log = new RecordingLog { OnWrite = static _ => throw new InvalidOperationException("the log fails") };
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>())).Throws(new EventRefusedException("later"));
		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = "http://localhost/" }, dispatcher.Object, log.CreateLogger<HttpController>());

		var response = await controller.ReceiveEvent(CreateTextRequest(url: "http://localhost/session/receiver", contentType: "text/plain", [0x61]), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
	}

	[TestMethod]
	[DataRow(false, true, Level.Warning)]
	[DataRow(false, false, Level.Info)]
	[DataRow(true, true, Level.Warning)]
	public async Task ServerWithoutPublicBaseUrlIsReportedOnlyWhenItRefusesEveryRequest(bool acceptAnyHost, bool listens, Level expected)
	{
		var log = new RecordingLog();
		var options = new HttpIoProcessorOptions { AcceptAnyHost = acceptAnyHost };

		await log.CreateLogger<HttpController>().WriteHttpOptions(eventId: 1, options, listens);

		var entry = log.Single(1);
		Assert.AreEqual(expected, entry.Level);
		Assert.Contains($"RefusesEveryRequest: [{!acceptAnyHost && listens}]", entry.Message!);
	}

	[TestMethod]
	[DataRow(4, HttpStatusCode.RequestEntityTooLarge)]
	[DataRow(0, HttpStatusCode.OK)]
	public async Task ContentLengthHeaderOverTheLimitIsRefusedAndZeroIsNoLimit(int maxMessageSize, HttpStatusCode expected)
	{
		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = "http://localhost/", MaxMessageSize = maxMessageSize }, Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>());
		var request = CreateTextRequest(url: "http://localhost/session/receiver", contentType: "text/plain", [0x61]);
		request.Headers["Content-Length"] = "10";

		var response = await controller.ReceiveEvent(request, CancellationToken.None);

		Assert.AreEqual(expected, response.StatusCode);
	}

	[TestMethod]
	[DataRow(false, "http://10.0.0.5:8080/app/session/receiver", HttpStatusCode.InternalServerError)]
	[DataRow(true, "http://10.0.0.5:8080/app/session/receiver", HttpStatusCode.OK)]
	[DataRow(true, "http://10.0.0.5:8080/other/session/receiver", HttpStatusCode.InternalServerError)]
	[DataRow(true, "http://10.0.0.5:8080//machines.example/app/session/receiver", HttpStatusCode.InternalServerError)]
	public async Task EventFromAProxyIsAcceptedOnlyWhenAllowedAndOnlyByItsPath(bool acceptAnyHost, string url, HttpStatusCode expected)
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = "https://machines.example/app/", AcceptAnyHost = acceptAnyHost }, dispatcher.Object);

		var response = await controller.ReceiveEvent(CreateTextRequest(url, contentType: "text/plain", [0x61]), CancellationToken.None);

		Assert.AreEqual(expected, response.StatusCode);
		dispatcher.Verify(
			value => value.Dispatch(SessionId.FromString("receiver"), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()),
			expected == HttpStatusCode.OK ? Times.Once() : Times.Never());
	}

	[TestMethod]
	public async Task EventFromAProxyIsRedirectedToTheHostOfTheStateMachine()
	{
		var dispatcher = new Mock<IExternalEventDispatcher<HttpIoProcessor>>();
		dispatcher.Setup(value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new StateMachineInAnotherHostException(message: "in another host", [new Uri("https://other.example/scxml/")]));
		var controller = CreateController(new HttpIoProcessorOptions { PublicBaseUrl = "https://machines.example/app/", AcceptAnyHost = true }, dispatcher.Object);

		var response = await controller.ReceiveEvent(
			CreateTextRequest(url: "http://10.0.0.5:8080/app/session/receiver?_scxmleventname=order.paid", contentType: "text/plain", [0x61]), CancellationToken.None);

		Assert.AreEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
		Assert.AreEqual(expected: "https://other.example/scxml/session/receiver?_scxmleventname=order.paid", response.Location?.AbsoluteUri);
	}

	private static HttpEventRequest CreateTextRequest(string url, string contentType, byte[] body) =>
		new()
		{
			Method = "POST",
			Url = new Uri(url),
			Headers = new NameValueCollection { { "Content-Type", contentType } },
			Body = new MemoryStream(body)
		};

	private static async Task<Uri?> Exchange(string kind, IExternalEventDispatcher<HttpIoProcessor> dispatcher, HttpStatusCode expected)
	{
		var baseUrl = $"http://localhost:{TestPort.Next()}/";
		var options = new HttpIoProcessorOptions { Binding = baseUrl, PublicBaseUrl = baseUrl, MaxMessageSize = kind == "oversize" ? 2 : 4096 };
		using var host = new LoopbackHttpHost(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
						 {
							 Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
							 HttpController = CreateController(options, dispatcher),
							 DisposeTokenBase = new DisposeToken(CancellationToken.None),
							 TaskMonitorBase = Mock.Of<ITaskMonitor>(),
							 LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
						 };
		using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await ((IIoProcessorHost)host).Start();
		await host.Started.Task.WaitAsync(cancellation.Token);
		var path = kind == "invalid-target" ? "unknown/receiver" : "session/receiver";
		if (kind is "text" or "form-query") path += "?_scxmleventname=query.event";
		if (kind == "oversize") path += "?Content-Length=10";
		using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + path);
		request.Headers.Add(name: "Origin", value: "http://sender.example/");
		request.Headers.Add(name: "SCXML-SendId", value: "send-id");
		request.Headers.Add(name: "SCXML-InvokeId", value: "invoke-id");
		request.Content = kind switch
						  {
							  "empty" or "invalid-target" => null,
							  "form" or "form-query"      => new StringContent(content: "_scxmleventname=form.event&value=hello+world", Encoding.UTF8, mediaType: "application/x-www-form-urlencoded"),
							  "json"                      => new StringContent(content: "{\"value\":\"hello\"}", Encoding.UTF8, mediaType: "application/json"),
							  "invalid-json"              => new StringContent(content: "{", Encoding.UTF8, mediaType: "application/json"),
							  "xml"                       => new StringContent(content: "<root>hello</root>", Encoding.UTF8, mediaType: "text/xml"),
							  "unsupported"               => new StringContent(content: "hello", Encoding.UTF8, mediaType: "application/octet-stream"),
							  _                           => new StringContent(content: "hello", Encoding.UTF8, mediaType: "text/plain")
						  };
		using var response = await SharedHttpClient.SendAsync(request, cancellation.Token);
		await ((IIoProcessorHost)host).Stop();
		Assert.AreEqual(expected, response.StatusCode);

		return response.Headers.Location;
	}

	private static HttpController CreateController(HttpIoProcessorOptions options, IExternalEventDispatcher<HttpIoProcessor> dispatcher, ILogger<HttpController>? logger = null) =>
		new(Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == options))
		{
			Logger = logger ?? Mock.Of<ILogger<HttpController>>(),
			ExternalEventDispatcher = dispatcher,
			HttpClientFactory = () => new HttpClient()
		};
}
