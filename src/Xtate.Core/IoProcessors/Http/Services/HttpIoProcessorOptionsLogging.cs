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

using Xtate.Logging;
using Xtate.Logging.Extensions;

namespace Xtate.IoProcessors.Http.Services;

/// <summary>
///     The record of the options of the HTTP I/O processor that every server of it writes once when it starts: the
///     effective
///     values, and a warning for the ones that take effect silently.
/// </summary>
public static class HttpIoProcessorOptionsLogging
{
	/// <summary>
	///     Writes the options of the HTTP I/O processor: Warning when <see cref="HttpIoProcessorOptions.AcceptAnyHost" /> is
	///     set or a server that listens refuses every request; Info otherwise.
	/// </summary>
	/// <param name="logger">The logger of the server.</param>
	/// <param name="eventId">The id of the record.</param>
	/// <param name="options">The options.</param>
	/// <param name="listens">Whether the server takes requests; an application that only sends needs no address of its own.</param>
	public static ValueTask WriteHttpOptions<TSource>(this ILogger<TSource> logger,
													  int eventId,
													  HttpIoProcessorOptions options,
													  bool listens)
	{
		var acceptAnyHost = options.AcceptAnyHost;
		var refusesEveryRequest = listens && options.RefusesEveryRequest;
		var level = acceptAnyHost || refusesEveryRequest ? Level.Warning : Level.Info;
		var publicBaseUrl = Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var uri) ? uri : null;

		return logger.Write(
			level,
			eventId,
			$@"HTTP I/O processor options. Binding: [{options.Binding:@binding}], PublicBaseUrl: [{publicBaseUrl?.ToLogString():@publicBaseUrl}], AcceptAnyHost: [{acceptAnyHost:@acceptAnyHost}] (the host of a request is not checked), MaxMessageSize: [{options.MaxMessageSize:@maxMessageSize}] (0 is no limit), Timeout: [{options.Timeout:@timeout}] (-1 is infinite), RefusesEveryRequest: [{refusesEveryRequest:@refusesEveryRequest}] (PublicBaseUrl is not set)");
	}
}
