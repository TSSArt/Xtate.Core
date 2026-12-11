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
using Xtate.Persistence;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.IoProcessors.Http.Services;

[InstantiatedByIoC]
public class HttpController
{
	private const string EventNameParameterName = @"_scxmleventname";

	private const string ContentLength = @"Content-Length";

	private const string MediaTypeApplicationFormUrlEncoded = @"application/x-www-form-urlencoded";

	private const string MediaTypeApplicationJson = @"application/json";

	private const string DefaultContentType = @"text/plain; charset=utf-8";

	private const string SessionPrefix = @"session/";

	private const string InvokePrefix = @"invoke/";

	private const string Origin = @"Origin";

	private const string ScxmlSendid = @"SCXML-SendId";

	private const string ScxmlInvokeid = @"SCXML-InvokeId";

	/// <summary>421 Misdirected Request; the older target frameworks have no name for it.</summary>
	private const int MisdirectedRequest = 421;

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

	public async ValueTask SendEvent(Uri target, IRouterEvent routerEvent, CancellationToken token)
	{
		var content = GetContent(routerEvent, out var eventNameInContent);

		if (content is not null && _options.MaxMessageSize > 0)
		{
			var writeLimitStream = new WriteLimitStream(_options.MaxMessageSize);
			await content.CopyToAsync(writeLimitStream, token).ConfigureAwait(false);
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

		using var httpResponseMessage = await httpClient.SendAsync(httpRequestMessage, token).ConfigureAwait(false);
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

	public async ValueTask ReceiveAndProcessEvent(HttpListener httpListener, CancellationToken token)
	{
		var context = await httpListener.GetContextAsync().WaitAsync(token).ConfigureAwait(false);

		await ProcessRequest(context, token).ConfigureAwait(false);
	}

	protected virtual async ValueTask<IIncomingEvent> CreateIncomingEvent(HttpListenerRequest request, CancellationToken token)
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

	protected virtual async ValueTask ProcessRequest(HttpListenerContext context, CancellationToken token)
	{
		try
		{
			var request = context.Request;

			var eventMessage = await CreateIncomingEvent(request, token).ConfigureAwait(false);

			Infra.NotNull(request.Url);

			if (TryMatchTarget(request.Url, out var targetServiceId))
			{
				await ExternalEventDispatcher.Dispatch(targetServiceId, eventMessage, token).ConfigureAwait(false);

				context.Response.StatusCode = (int)HttpStatusCode.OK;
			}
			else
			{
				Infra.Fail();
			}
		}
		catch (HttpRequestProcessException ex)
		{
			context.Response.StatusCode = (int)ex.StatusCode;
		}
		catch (StateMachineInAnotherHostException ex) when (ex.HostUri is { } hostUri && context.Request.Url is { } url)
		{
			// The event belongs to the host with this address: the sender repeats the request there, as it is.
			context.Response.RedirectLocation = new Uri(hostUri, _base.MakeRelativeUri(url)).AbsoluteUri;
			context.Response.StatusCode = (int)HttpStatusCode.TemporaryRedirect;
		}
		catch (StateMachineInAnotherHostException)
		{
			// The event belongs to another host, and which one is not known.
			context.Response.StatusCode = MisdirectedRequest;
		}
		catch (EventRefusedException)
		{
			// The event was not taken, and the sender sends it again later.
			context.Response.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
		}
		catch (Exception)
		{
			context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
		}
		finally
		{
			context.Response.Close();
		}
	}

	protected async ValueTask<(string EventName, DataModelValue Data)> GetEventNameAndData(HttpListenerRequest request, CancellationToken token)
	{
		static string? Normalize(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;

		var eventName = Normalize(request.QueryString[EventNameParameterName]);

		if (!request.HasEntityBody)
		{
			return (eventName ?? request.HttpMethod, DataModelValue.Undefined);
		}

		var contentType = new ContentType(request.ContentType ?? DefaultContentType);
		var contentLength = request.QueryString[ContentLength] is { } contentLengthValue ? long.Parse(contentLengthValue) : (long?)null;

		if (contentLength > _options.MaxMessageSize)
		{
			throw new HttpRequestProcessException(Resources.Exception_ContentLengthExceedsTheMaximumAllowedLength) { StatusCode = HttpStatusCode.RequestEntityTooLarge };
		}

		var stream = _options.MaxMessageSize > 0 ? new ReadLimitStream(request.InputStream, _options.MaxMessageSize) : request.InputStream;

		await using (stream.ConfigureAwait(false))
		{
			DataModelValue data;

			switch (contentType.MediaType)
			{
				case MediaTypeNames.Text.Plain:
				{
					using var reader = new StreamReader(stream, request.ContentEncoding);
					data = await reader.ReadToEndAsync(token).ConfigureAwait(false);

					break;
				}

				case MediaTypeApplicationFormUrlEncoded:
				{
					using var reader = new StreamReader(stream, request.ContentEncoding);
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

			return (eventName ?? request.HttpMethod, data);
		}
	}
}
