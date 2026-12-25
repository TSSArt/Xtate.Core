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

using System.Net;
using Xtate.IoC.Options;
using Xtate.IoProcessors.Http.Internal;
using Xtate.Logging;

namespace Xtate.IoProcessors.Http.Services;

[InstantiatedByIoC]
public class HttpIoProcessorHost : ResilientIoProcessorHostBase, IDisposable
{
	private const int OptionsEventId = 13201;

	private const int ListeningEventId = 13202;

	private const int BadRequestEventId = 13204;

	private readonly HttpIoProcessorOptions _options;

	public HttpIoProcessorHost(IOptions<HttpIoProcessorOptions> options)
	{
		_options = options.Value;
		Listener = CreateListener();
	}

	protected HttpListener Listener { get; private set; }

	public required HttpController HttpController { private get; [SetByIoC] init; }

	public required ILogger<HttpIoProcessorHost> Logger { private get; [SetByIoC] init; }

	protected override string? Address => _options.Binding;

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			StopListener();

			Listener.Close();
		}
	}

	protected override async ValueTask Start()
	{
		// Once at the start of the host: the options take effect silently, and a restart of the listener does not repeat them.
		await Logger.WriteHttpOptions(OptionsEventId, _options, Listener.Prefixes.Count > 0).ConfigureAwait(false);

		await base.Start().ConfigureAwait(false);
	}

	protected override async Task ProtectedBackgroundProcess()
	{
		if (Listener == null)
		{
			return;
		}

		StartListener();

		var prefixes = string.Join(separator: @", ", Listener.Prefixes);

		if (prefixes.Length > 0)
		{
			await Logger.Write(Level.Info, ListeningEventId, $@"HTTP listener listens. Prefixes: [{prefixes:@prefixes}]").ConfigureAwait(false);
		}
		else
		{
			await Logger.Write(Level.Info, ListeningEventId, message: @"HTTP listener has no Binding: no event is received, the application only sends.").ConfigureAwait(false);
		}

		try
		{
			await ServeRequests(async token => await Listener.GetContextAsync().WaitAsync(token).ConfigureAwait(false), ProcessRequest).ConfigureAwait(false);
		}
		finally
		{
			StopListener();
		}
	}

	private async ValueTask ProcessRequest(HttpListenerContext context, CancellationToken token)
	{
		var request = context.Request;
		var response = context.Response;

		try
		{
			// HttpListener gives no address when it cannot read the one of the request.
			if (request.Url is not { } url)
			{
				response.StatusCode = (int)HttpStatusCode.BadRequest;

				await Logger.Write(
								Level.Info, BadRequestEventId,
								$@"HTTP request without an address is refused. Method: [{request.HttpMethod:@method}], RemoteAddress: [{request.RemoteEndPoint?.Address:@remoteAddress}]")
							.ConfigureAwait(false);

				return;
			}

			var body = request.HasEntityBody ? new HttpListenerBodyStream(context, token) : null;

			var eventRequest = new HttpEventRequest
							   {
								   Method = request.HttpMethod,
								   Url = url,
								   Headers = request.Headers,
								   Body = body
							   };

			// The answer when the event is not known to be taken: the default of the listener is 200.
			response.StatusCode = (int)HttpStatusCode.InternalServerError;

			var eventResponse = await HttpController.ReceiveEvent(eventRequest, token).ConfigureAwait(false);

			if (body is { IsAborted: true })
			{
				return;
			}

			response.StatusCode = (int)eventResponse.StatusCode;

			if (eventResponse.Location is { } location)
			{
				response.RedirectLocation = location.AbsoluteUri;
			}
		}
		finally
		{
			response.Close();
		}
	}

	/// <summary>
	///     Starts a new listener: one whose start failed has closed itself (HttpListener does that) and cannot start
	///     again, so the next attempt after a taken address would fail for ever.
	/// </summary>
	protected virtual void StartListener()
	{
		Listener.Close();
		Listener = CreateListener();
		Listener.Start();
	}

	private HttpListener CreateListener()
	{
		var listener = new HttpListener();

		if (_options.Binding is { } binding)
		{
			// A prefix of HttpListener always ends with a slash.
			listener.Prefixes.Add(binding.EndsWith(value: @"/", StringComparison.Ordinal) ? binding : binding + @"/");
		}

		return listener;
	}

	// A listener whose start failed has closed itself (HttpListener does that), and Stop on a closed listener throws.
	protected virtual void StopListener()
	{
		if (Listener.IsListening)
		{
			Listener.Stop();
		}
	}
}
