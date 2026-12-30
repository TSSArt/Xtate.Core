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

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Http;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoProcessors.Http.Internal;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.IoProcessors.Http.Services;

[InstantiatedByIoC]
public class HttpController
{
	private const int SendRefusedEventId = 13101;

	private const int EventSentEventId = 13102;

	private const int RequestAddressMismatchEventId = 13103;

	private const int RequestRefusedEventId = 13104;

	private const int RedirectedEventId = 13105;

	private const int MisdirectedEventId = 13106;

	private const int RefusedEventId = 13107;

	private const int ReceiveFailedEventId = 13108;

	private const int UnknownCharsetEventId = 13109;

	private const string EventNameParameterName = @"_scxmleventname";

	private const string ContentLength = @"Content-Length";

	private const string ContentTypeHeader = @"Content-Type";

	private const string MediaTypeApplicationFormUrlEncoded = @"application/x-www-form-urlencoded";

	private const string MediaTypeApplicationJson = @"application/json";

	private const string DefaultContentType = @"text/plain; charset=utf-8";

	private const string SessionPrefix = @"session/";

	private const string InvokePrefix = @"invoke/";

	private const string Origin = @"Origin";

	private const string ScxmlSendid = @"SCXML-SendId";

	private const string ScxmlInvokeid = @"SCXML-InvokeId";

	/// <summary>421 Misdirected Request; the older target frameworks have no name for it.</summary>
	private const HttpStatusCode MisdirectedRequest = (HttpStatusCode)421;

	private static readonly FullUri HttpIoProcessorOriginType = new(@"http://www.w3.org/TR/scxml/#BasicHTTPEventProcessor");

	private readonly Uri _base;

	private readonly Uri _invokeBase;

	private readonly HttpIoProcessorOptions _options;

	private readonly Uri _sessionBase;

	public HttpController(IOptions<HttpIoProcessorOptions> options)
	{
		_options = options.Value;

		_base = new Uri(new Uri(_options.PublicBaseUrl), relativeUri: @".");
		_sessionBase = new Uri(_base, SessionPrefix);
		_invokeBase = new Uri(_base, InvokePrefix);
	}

	public required ILogger<HttpController> Logger { private get; [SetByIoC] init; }

	public required IExternalEventDispatcher<HttpIoProcessor> ExternalEventDispatcher { private get; [SetByIoC] init; }

	public required Func<HttpClient> HttpClientFactory { private get; [SetByIoC] init; }

	public FullUri ToInvokeTarget(InvokeId invokeId) => new(_invokeBase, invokeId.ToString());

	public FullUri ToSessionTarget(SessionId sessionId) => new(_sessionBase, sessionId.ToString());

	public bool TryMatchTarget(Uri target, [MaybeNullWhen(false)] out ServiceId serviceId)
	{
		serviceId = null;

		if (target.Scheme != _base.Scheme)
		{
			return false;
		}

		if (target.Host != _base.Host)
		{
			return false;
		}

		if (target.Port != _base.Port)
		{
			return false;
		}

		var targetPath = target.AbsolutePath;
		var basePath = _base.AbsolutePath;

		if (!targetPath.StartsWith(basePath, StringComparison.Ordinal))
		{
			return false;
		}

		var startIndex = basePath.Length;
		var idIndex = targetPath.IndexOf(value: '/', startIndex) + 1;

		if (idIndex <= 0)
		{
			return false;
		}

		switch (targetPath.AsSpan()[startIndex..idIndex])
		{
			case SessionPrefix:
				serviceId = SessionId.FromString(targetPath[idIndex..]);

				break;

			case InvokePrefix:
				serviceId = InvokeId.FromString(targetPath[idIndex..]);

				break;

			default:
				return false;
		}

		return true;
	}

	/// <summary>
	///     The target of this host in the host that has the state machine; <see langword="null" /> when no HTTP address of
	///     that host is known, or it is the address of this host.
	/// </summary>
	public Uri? GetTargetInAnotherHost(StateMachineInAnotherHostException exception, Uri target) =>
		GetHostUri(exception) is { } hostUri && !IsOwnAddress(hostUri) ? new Uri(hostUri, _base.MakeRelativeUri(target)) : null;

	private static Uri? GetHostUri(StateMachineInAnotherHostException exception) => exception.GetHostUri(Uri.UriSchemeHttps) ?? exception.GetHostUri(Uri.UriSchemeHttp);

	/// <summary>
	///     The state machine is in the host that had the address of this one before: this one was started in its place, and
	///     the directory does not know yet that the other one is gone.
	/// </summary>
	private bool IsInPreviousHost(Exception exception) => exception is StateMachineInAnotherHostException inAnotherHost && GetHostUri(inAnotherHost) is { } hostUri && IsOwnAddress(hostUri);

	/// <summary>Told by what is sent there: with and without the last segment it may be the same address.</summary>
	private bool IsOwnAddress(Uri hostUri) => new Uri(hostUri, SessionPrefix) == _sessionBase;

	public async ValueTask SendEvent(Uri target, IRouterEvent routerEvent, CancellationToken token)
	{
		var content = GetContent(routerEvent, out var eventNameInContent);

		if (content is not null && _options.MaxMessageSize > 0)
		{
			var writeLimitStream = new WriteLimitStream(_options.MaxMessageSize);

			try
			{
				await content.CopyToAsync(writeLimitStream, token).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is IOException or HttpRequestException { InnerException: IOException })
			{
				// The sender logs the exception itself; it does not say which event and how large a limit.
				await Logger.Write(
								Level.Debug,
								SendRefusedEventId,
								$@"Event is larger than MaxMessageSize, it is not sent. Target: [{target.ToLogString():@target}], EventName: [{routerEvent.Name:@eventName}], SendId: [{routerEvent.SendId:@sendId}], MaxMessageSize: [{_options.MaxMessageSize:@maxMessageSize}]")
							.ConfigureAwait(false);

				throw;
			}
		}

		var targetUri = target.ToString();

		if (!routerEvent.Name.IsDefault && !eventNameInContent)
		{
			targetUri = QueryStringHelper.AddQueryString(targetUri, EventNameParameterName, routerEvent.Name.ToString()!);
		}

		using var httpClient = HttpClientFactory();
		httpClient.Timeout = _options.Timeout;

		using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, targetUri);

		httpRequestMessage.Content = content;

		if (GetSenderTarget(routerEvent.SenderServiceId) is { } origin)
		{
			httpRequestMessage.Headers.Add(Origin, origin.ToString());
		}

		if (routerEvent.SendId is { } sendId)
		{
			httpRequestMessage.Headers.Add(ScxmlSendid, sendId.ToString());
		}

		if (routerEvent.InvokeId is { } invokeId)
		{
			httpRequestMessage.Headers.Add(ScxmlInvokeid, invokeId.ToString());
		}

		var stopwatch = Stopwatch.StartNew();

		using var httpResponseMessage = await httpClient.SendAsync(httpRequestMessage, token).ConfigureAwait(false);

		// A failure of the send is logged by the sender, without the target: this record has it.
		await Logger.Write(
						Level.Debug,
						EventSentEventId,
						$@"Event is sent over HTTP. Target: [{target.ToLogString():@target}], EventName: [{routerEvent.Name:@eventName}], SendId: [{routerEvent.SendId:@sendId}], SenderServiceId: [{routerEvent.SenderServiceId:@senderServiceId}], StatusCode: [{(int)httpResponseMessage.StatusCode:@statusCode}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
					.ConfigureAwait(false);

		httpResponseMessage.EnsureSuccessStatusCode();
	}

	private FullUri GetSenderTarget(ServiceId senderId) =>
		senderId switch
		{
			SessionId sessionId => ToSessionTarget(sessionId),
			InvokeId invokeId   => ToInvokeTarget(invokeId),
			_                   => throw Infra.Unmatched(senderId)
		};

	private static HttpContent? GetContent(IRouterEvent routerEvent, out bool eventNameInContent)
	{
		var data = routerEvent.Data;
		eventNameInContent = false;

		switch (data.Type)
		{
			case DataModelValueType.Undefined:
			case DataModelValueType.Null:
				return null;

			case DataModelValueType.String:
				return new StringContent(data.AsString(), Encoding.UTF8, MediaTypeNames.Text.Plain);

			case DataModelValueType.List:
			{
				var dataModelList = data.AsList();

				if (IsStringDictionary(dataModelList))
				{
					eventNameInContent = true;

					return new FormUrlEncodedContent(GetParameters(routerEvent.Name, dataModelList));
				}

				return new XmlHttpContent(data);
			}

			case DataModelValueType.Boolean:
			case DataModelValueType.Number:
			case DataModelValueType.DateTime:
				return new XmlHttpContent(data);

			default:
				throw Infra.Unmatched(data.Type);
		}
	}

	private static bool IsStringDictionary(DataModelList dataModelList)
	{
		foreach (var (key, value) in dataModelList.KeyValues)
		{
			if (key is null || value.Type is not (DataModelValueType.Undefined or DataModelValueType.Null or DataModelValueType.String))
			{
				return false;
			}
		}

		return true;
	}

	private static IEnumerable<KeyValuePair<string, string>> GetParameters(EventName eventName, DataModelList? dataModelList)
	{
		if (!eventName.IsDefault)
		{
			yield return new KeyValuePair<string, string>(EventNameParameterName, eventName.ToString()!);
		}

		if (dataModelList is not null)
		{
			foreach (var (key, value) in dataModelList.KeyValues)
			{
				yield return new KeyValuePair<string, string>(key!, value.AsStringOrDefault() ?? string.Empty);
			}
		}
	}

	/// <summary>
	///     Dispatches the event a request carries to the session or the invoked service its address names, and says how the
	///     server answers the request. Throws nothing: every failure is a status.
	/// </summary>
	public async ValueTask<HttpEventResponse> ReceiveEvent(HttpEventRequest request, CancellationToken token)
	{
		var url = _options.AcceptAnyHost ? ToPublicUrl(request.Url) : request.Url;
		IIncomingEvent? incomingEvent = null;
		ServiceId? targetServiceId = null;

		try
		{
			incomingEvent = await CreateIncomingEvent(request, token).ConfigureAwait(false);

			if (!TryMatchTarget(url, out targetServiceId))
			{
				await Logger.Write(
								Level.Warning,
								RequestAddressMismatchEventId,
								$@"HTTP request does not match PublicBaseUrl, it is refused. Method: [{request.Method:@method}], Address: [{request.Url.ToLogString():@address}], Expected: [{_base.ToLogString():@expected}]")
							.ConfigureAwait(false);

				return new HttpEventResponse(HttpStatusCode.InternalServerError);
			}

			await ExternalEventDispatcher.Dispatch(targetServiceId, incomingEvent, token).ConfigureAwait(false);

			return new HttpEventResponse(HttpStatusCode.OK);
		}
		catch (HttpRequestProcessException ex)
		{
			await Logger.Write(
							Level.Warning,
							RequestRefusedEventId,
							$@"HTTP request is refused. Status: [{(int)ex.StatusCode:@status}], Method: [{request.Method:@method}], Path: [{request.Url.AbsolutePath:@path}], MediaType: [{request.Headers[ContentTypeHeader]?.Split(';')[0].Trim():@mediaType}], MaxMessageSize: [{_options.MaxMessageSize:@maxMessageSize}]",
							ex)
						.ConfigureAwait(false);

			return new HttpEventResponse(ex.StatusCode);
		}
		catch (StateMachineInAnotherHostException ex) when (GetTargetInAnotherHost(ex, url) is { } location)
		{
			await Logger.Write(
							Level.Info,
							RedirectedEventId,
							$@"Event is for a state machine in another host, the sender is redirected. TargetServiceId: [{targetServiceId:@targetServiceId}], EventName: [{incomingEvent?.Name:@eventName}], Location: [{location.ToLogString():@location}]")
						.ConfigureAwait(false);

			// The event belongs to the host with this address: the sender repeats the request there, as it is.
			return new HttpEventResponse(HttpStatusCode.TemporaryRedirect, location);
		}
		catch (Exception ex) when (ex is EventRefusedException || IsInPreviousHost(ex))
		{
			await Logger.Write(
							Level.Info,
							RefusedEventId,
							$@"Event is not taken, the sender sends it again later. TargetServiceId: [{targetServiceId:@targetServiceId}], EventName: [{incomingEvent?.Name:@eventName}], SendId: [{incomingEvent?.SendId:@sendId}], Reason: [{ex.Message:@reason}]")
						.ConfigureAwait(false);

			// The event was not taken, and the sender sends it again later.
			return new HttpEventResponse(HttpStatusCode.ServiceUnavailable);
		}
		catch (StateMachineInAnotherHostException ex)
		{
			await Logger.Write(
							Level.Warning,
							MisdirectedEventId,
							$@"Event is for a state machine in another host that is not known, the sender cannot go on. TargetServiceId: [{targetServiceId:@targetServiceId}], EventName: [{incomingEvent?.Name:@eventName}]",
							ex)
						.ConfigureAwait(false);

			// The event belongs to another host, and which one is not known.
			return new HttpEventResponse(MisdirectedRequest);
		}
		catch (Exception ex)
		{
			// A cancelled token is the stop of the server or a client that went away.
			await Logger.Write(
							token.IsCancellationRequested ? Level.Debug : Level.Error,
							ReceiveFailedEventId,
							$@"Receiving of an HTTP event failed. Method: [{request.Method:@method}], Path: [{request.Url.AbsolutePath:@path}], TargetServiceId: [{targetServiceId:@targetServiceId}], SendId: [{incomingEvent?.SendId:@sendId}]",
							ex)
						.ConfigureAwait(false);

			return new HttpEventResponse(HttpStatusCode.InternalServerError);
		}
	}

	/// <summary>The address the sender used, when a proxy passed the request on to another one.</summary>
	private Uri ToPublicUrl(Uri url) => new UriBuilder(url) { Scheme = _base.Scheme, Host = _base.Host, Port = _base.Port }.Uri;

	protected virtual async ValueTask<IIncomingEvent> CreateIncomingEvent(HttpEventRequest request, CancellationToken token)
	{
		var (eventName, data) = await GetEventNameAndData(request, token).ConfigureAwait(false);

		return new IncomingEvent
			   {
				   Name = EventName.FromString(eventName),
				   Type = EventType.External,
				   Data = data,
				   Origin = request.Headers[Origin] is { } origin ? new FullUri(origin) : null,
				   OriginType = HttpIoProcessorOriginType,
				   InvokeId = request.Headers[ScxmlInvokeid] is { } invokeId ? InvokeId.FromString(invokeId) : null,
				   SendId = request.Headers[ScxmlSendid] is { } sendId ? SendId.FromString(sendId) : null
			   };
	}

	private async ValueTask<(string EventName, DataModelValue Data)> GetEventNameAndData(HttpEventRequest request, CancellationToken token)
	{
		static string? Normalize(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;

		var queryString = QueryStringHelper.ParseQuery(request.Url.Query);
		var eventName = Normalize(queryString[EventNameParameterName]);

		if (request.Body is not { } body)
		{
			return (eventName ?? request.Method, DataModelValue.Undefined);
		}

		var contentType = new ContentType(request.Headers[ContentTypeHeader] ?? DefaultContentType);

		// Refused before the body is read; without the header the stream below keeps the limit. 0 is no limit.
		if (_options.MaxMessageSize > 0 && long.TryParse(request.Headers[ContentLength], NumberStyles.None, CultureInfo.InvariantCulture, out var contentLength) &&
			contentLength > _options.MaxMessageSize)
		{
			throw new HttpRequestProcessException(Resources.Exception_ContentLengthExceedsTheMaximumAllowedLength) { StatusCode = HttpStatusCode.RequestEntityTooLarge };
		}

		var stream = _options.MaxMessageSize > 0 ? new ReadLimitStream(body, _options.MaxMessageSize) : body;

		await using (stream.ConfigureAwait(false))
		{
			DataModelValue data;

			switch (contentType.MediaType)
			{
				case MediaTypeNames.Text.Plain:
				{
					using var reader = new StreamReader(stream, await GetEncoding(contentType).ConfigureAwait(false));
					data = await reader.ReadToEndAsync(token).ConfigureAwait(false);

					break;
				}

				case MediaTypeApplicationFormUrlEncoded:
				{
					using var reader = new StreamReader(stream, await GetEncoding(contentType).ConfigureAwait(false));
					var formUrl = await reader.ReadToEndAsync(token).ConfigureAwait(false);
					var nameValueCollection = QueryStringHelper.ParseQuery(formUrl);

					var vars = new DataModelList();

					foreach (string key in nameValueCollection.Keys)
					{
						foreach (var value in nameValueCollection.GetValues(key)!)
						{
							if (key == EventNameParameterName)
							{
								eventName ??= Normalize(nameValueCollection[key]);
							}
							else
							{
								vars.Add(key, value);
							}
						}
					}

					data = vars;

					break;
				}
				case MediaTypeNames.Text.Xml:
				{
					data = await DataModelConverter.FromXmlAsync(stream, token).ConfigureAwait(false);

					break;
				}

				case MediaTypeApplicationJson:
				{
					data = await DataModelConverter.FromJsonAsync(stream, token).ConfigureAwait(false);

					break;
				}

				default:
					throw new HttpRequestProcessException(Res.Format(Resources.Exception_UnsupportedMediaType, contentType.MediaType)) { StatusCode = HttpStatusCode.UnsupportedMediaType };
			}

			return (eventName ?? request.Method, data);
		}
	}

	private async ValueTask<Encoding> GetEncoding(ContentType contentType)
	{
		if (contentType.CharSet is not { Length: > 0 } charSet)
		{
			return Encoding.UTF8;
		}

		try
		{
			return Encoding.GetEncoding(charSet);
		}
		catch (ArgumentException)
		{
			// The text of the event may be wrong when the sender meant another encoding.
			await Logger.Write(Level.Warning, UnknownCharsetEventId, $@"Charset of the request is unknown, UTF-8 is used. CharSet: [{charSet:@charSet}]").ConfigureAwait(false);

			return Encoding.UTF8;
		}
	}
}
