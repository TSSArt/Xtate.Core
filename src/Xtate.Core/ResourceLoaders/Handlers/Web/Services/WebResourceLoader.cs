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
using System.IO;
using System.Net.Http;
using System.Net.Mime;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Security;
using Xtate.TaskMonitor;

namespace Xtate.ResourceLoaders.Web.Services;

[InstantiatedByIoC]
public class WebResourceLoader : IResourceLoader
{
	[InstantiatedByIoC]
	public class Provider() : ResourceLoaderProviderBase<WebResourceLoader>(uri => uri is { IsAbsoluteUri: true, Scheme: @"http" or @"https" });

	private const int StatusNotSuccessEventId = 16101;

	public required ILogger<WebResourceLoader> Logger { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

	public required Func<Stream, ContentType?, Resource> ResourceFactory { private get; [SetByIoC] init; }

	public required Func<HttpClient> HttpClientFactory { private get; [SetByIoC] init; }

	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

#region Interface IResourceLoader

	/// <exception cref="StateMachineSecurityException">
	///     The state machine has no
	///     <see cref="SecurityPermissions.LoadExternalResources" />.
	/// </exception>
	public virtual async ValueTask<Resource> Request(Uri uri, NameValueCollection? headers)
	{
		SecurityContext.Demand(SecurityPermissions.LoadExternalResources);

		using var request = CreateRequestMessage(uri, headers);
		using var httpClient = HttpClientFactory();

		var stopwatch = Stopwatch.StartNew();
		var response = await httpClient.SendAsync(request, DisposeToken).ConfigureAwait(false);
		var contentType = response.Content.Headers.ContentType?.MediaType is { Length: > 0 } value ? new ContentType(value) : null;

		if (!response.IsSuccessStatusCode)
		{
			// The page of a 404 or 500 is not the document: the machine would fail later with a parse error, or run a wrong text.
			// The record is not awaited: the state machine itself may be loaded here, and the enrichers of the interpreter wait for that state machine.
			Logger.Write(
					  Level.Warning,
					  StatusNotSuccessEventId,
					  $@"Web resource is not loaded, the answer is not a success. Uri: [{uri.ToLogString():@uri}], StatusCode: [{(int)response.StatusCode:@statusCode}], ContentType: [{contentType?.MediaType:@contentType}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
				  .Forget(TaskMonitor);

			try
			{
				response.EnsureSuccessStatusCode();
			}
			finally
			{
				response.Dispose();
			}
		}

#if NET5_0_OR_GREATER
		var stream = await response.Content.ReadAsStreamAsync(DisposeToken).ConfigureAwait(false);
#else
		var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
#endif

		return ResourceFactory(stream, contentType);
	}

#endregion

	protected virtual HttpRequestMessage CreateRequestMessage(Uri uri, NameValueCollection? headers)
	{
		var httpRequestMessage = new HttpRequestMessage(HttpMethod.Get, uri);

		if (headers is not null)
		{
			for (var i = 0; i < headers.Count; i++)
			{
				if (headers.GetKey(i) is { Length: > 0 } key)
				{
					httpRequestMessage.Headers.Add(key, headers.Get(i));
				}
			}
		}

		return httpRequestMessage;
	}
}
