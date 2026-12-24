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
using System.Diagnostics;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using Xtate.DataTypes;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Security;
using Xtate.StateMachineHost;

namespace Xtate.ExternalServices.HttpClient.Services;

[InstantiatedByIoC]
public class HttpClientService : ExternalServiceBase
{
	[InstantiatedByIoC]
	public class Provider() : ExternalServiceProviderBase<HttpClientService>(type: @"http://xtate.net/scxml/service/#HTTPClient", alias: @"http");

	private const int RequestEventId = 17001;

	private const int RequestFailedEventId = 17002;

	private const int ContentNotReadEventId = 17003;

	private const int DefaultContentEventId = 17004;

	private const int HeadersSkippedEventId = 17005;

	public required IList<HttpClientMimeTypeHandler> MimeTypeHandlers { private get; [SetByIoC] init; }

	public required System.Net.Http.HttpClient HttpClient { private get; [SetByIoC] init; }

	/// <summary>The security context of the state machine that invokes the service.</summary>
	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

	public required ILogger<HttpClientService> Logger { private get; [SetByIoC] init; }

	/// <summary>The invoke of the service: the session of the logger is the one of the machine that invokes.</summary>
	public required IExternalServiceInvokeId ExternalServiceInvokeId { private get; [SetByIoC] init; }

	private static NameValueCollection? CreateHeadersCollection(in DataModelValue value, out List<string?>? skippedNames)
	{
		var headers = value.AsListOrEmpty();

		var pairs = headers.IsObject
			? from pair in headers.KeyValues select (Name: pair.Key, Value: pair.Value.AsStringOrDefault())
			: from item in headers select (Name: item.AsListOrEmpty()["name"].AsStringOrDefault(), Value: item.AsListOrEmpty()["value"].AsStringOrDefault());

		NameValueCollection? collection = null;
		skippedNames = null;

		foreach (var (nm, val) in pairs)
		{
			if (!string.IsNullOrEmpty(nm) && val is not null)
			{
				(collection ??= []).Add(nm, val);
			}
			else
			{
				(skippedNames ??= []).Add(nm);
			}
		}

		return collection;
	}

	protected override async ValueTask<DataModelValue> Execute()
	{
		SecurityContext.Demand(SecurityPermissions.InvokeNetworkServices);

		var parameters = Parameters.AsListOrEmpty();
		var method = parameters["method"].AsStringOrDefault() ?? @"get";
		var accept = parameters["accept"].AsStringOrDefault();
		var contentType = parameters["contentType"].AsStringOrDefault();
		var headers = CreateHeadersCollection(parameters["headers"], out var skippedNames);

		if (skippedNames is not null)
		{
			// Names only, never the values.
			await Logger.Write(
							Level.Debug,
							HeadersSkippedEventId,
							$@"Request headers without a name or a string value are left out. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], Names: [{string.Join(separator: @", ", skippedNames):@names}]")
						.ConfigureAwait(false);
		}

		var response = await DoRequest(method, contentType, accept, headers).ConfigureAwait(false);

		return new DataModelList
			   {
				   { "statusCode", response.StatusCode },
				   { "statusDescription", response.StatusDescription },
				   { "webExceptionStatus", response.ExceptionStatus },
				   { "headers", GetResponseHeaderList(response) },
				   { "content", response.Content }
			   };
	}

	private static DataModelList GetResponseHeaderList(Response response)
	{
		if (response.Headers is not { } responseHeaders)
		{
			return DataModelList.Empty;
		}

		DataModelList? list = null;

		for (var i = 0; i < responseHeaders.Count; i++)
		{
			if (responseHeaders.GetKey(i) is not { } name)
			{
				continue;
			}

			if (responseHeaders.GetValues(i) is not { Length: > 0 } values)
			{
				continue;
			}

			(list ??= []).Add(new DataModelList { { "name", name }, { "value", string.Join(separator: @", ", values) } });
		}

		return list ?? DataModelList.Empty;
	}

	private static StringContent? CreateDefaultContent(in DataModelValue content) => content.ToObject()?.ToString() is { Length: > 0 } body ? new StringContent(body, Encoding.UTF8) : null;

	private async ValueTask<Response> DoRequest(string method,
												string? contentType,
												string? accept,
												NameValueCollection? headers)
	{
		Infra.NotNull(Source);

		using var request = new HttpRequestMessage(new HttpMethod(method), Source);

		if (headers is not null)
		{
			foreach (var key in headers.AllKeys)
			{
				foreach (var value in headers.GetValues(key)!)
				{
					request.Headers.Add(key!, value);
				}
			}
		}

		if (accept is not null)
		{
			request.Headers.Accept.ParseAdd(accept);
		}

		var contentTypeObj = contentType is not null ? new ContentType(contentType) : null;

		foreach (var handler in MimeTypeHandlers)
		{
			handler.PrepareRequest(request, contentTypeObj, Parameters.AsListOrEmpty(), Content);
		}

		await SetContent(request, contentTypeObj).ConfigureAwait(false);

		HttpResponseMessage response;
		var stopwatch = Stopwatch.StartNew();

		try
		{
			response = await HttpClient.SendAsync(request, DestroyToken).ConfigureAwait(false);
		}
		catch (HttpRequestException ex)
		{
			// The machine gets a normal answer with status 0 and the message; the type, the inner exception and the stack are only here.
			await Logger.Write(
							Level.Warning,
							RequestFailedEventId,
							$@"HTTP request failed. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], Method: [{method:@method}], Target: [{Source.ToLogString():@target}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]",
							ex)
						.ConfigureAwait(false);

			return new Response { ExceptionStatus = ex.Message };
		}

		using (response)
		{
			await Logger.Write(
							Level.Debug,
							RequestEventId,
							$@"HTTP request is done. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], Method: [{method:@method}], Target: [{Source.ToLogString():@target}], StatusCode: [{(int)response.StatusCode:@statusCode}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
						.ConfigureAwait(false);

			var responseHeaders = new NameValueCollection();

			foreach (var pair in response.Headers)
			{
				foreach (var value in pair.Value)
				{
					responseHeaders.Add(pair.Key, value);
				}
			}

			return new Response
				   {
					   StatusCode = (int)response.StatusCode,
					   StatusDescription = response.ReasonPhrase,
					   Headers = responseHeaders,
					   Content = await ReadContent(response, DestroyToken).ConfigureAwait(false)
				   };
		}
	}

	private async ValueTask<DataModelValue> ReadContent(HttpResponseMessage response, CancellationToken token)
	{
		foreach (var handler in MimeTypeHandlers)
		{
			if (await handler.TryParseResponseAsync(response, Parameters.AsListOrEmpty(), token).ConfigureAwait(false) is { } data)
			{
				return data;
			}
		}

		// A body that no handler reads reaches the machine as empty content. An answer without a body is not reported; .NET Framework has no content then.
		if (response.Content is { } content && content.Headers.ContentLength != 0)
		{
			await Logger.Write(
							Level.Warning,
							ContentNotReadEventId,
							$@"HTTP response content is not read, no handler knows its media type. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], MediaType: [{content.Headers.ContentType?.MediaType:@mediaType}], StatusCode: [{(int)response.StatusCode:@statusCode}], ContentLength: [{content.Headers.ContentLength:@contentLength}], Target: [{Source?.ToLogString():@target}]")
						.ConfigureAwait(false);
		}

		return default;
	}

	private async ValueTask SetContent(HttpRequestMessage request, ContentType? contentType)
	{
		HttpContent? httpContent = null;

		foreach (var handler in MimeTypeHandlers)
		{
			httpContent = handler.TryCreateHttpContent(request, contentType, Parameters.AsListOrEmpty(), Content);

			if (httpContent != null)
			{
				break;
			}
		}

		if (httpContent is null && CreateDefaultContent(Content) is { } defaultContent)
		{
			httpContent = defaultContent;

			// Whatever contentType asked for, the content of a type no handler knows goes out as text.
			await Logger.Write(
							Level.Debug,
							DefaultContentEventId,
							$@"No handler knows the content type, the content is sent as text. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], RequestedContentType: [{contentType?.MediaType:@requestedContentType}], UsedContentType: [{defaultContent.Headers.ContentType?.MediaType:@usedContentType}]")
						.ConfigureAwait(false);
		}

		if (httpContent is null)
		{
			return;
		}

		request.Content = httpContent;
	}

	private record Response
	{
		public int StatusCode { get; init; }

		public string? StatusDescription { get; init; }

		public string? ExceptionStatus { get; init; }

		public DataModelValue Content { get; init; }

		public NameValueCollection? Headers { get; init; }
	}
}
