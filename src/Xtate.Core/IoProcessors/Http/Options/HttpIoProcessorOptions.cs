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

namespace Xtate.IoProcessors.Http;

/// <summary>
///     The options of the HTTP I/O processor, the same for every server that receives its events. What only one server
///     knows
///     is in the options of that server.
/// </summary>
[InstantiatedByIoC]
public class HttpIoProcessorOptions
{
	private const string DefaultPublicBaseUrl = @"http://notexist.invalid/";

	/// <summary>
	///     Where the server listens: <c>scheme://host:port/path/</c>, the port and the path optional. The scheme is
	///     <c>http</c>
	///     or <c>https</c>; the host is <c>+</c> or <c>*</c> for every address of the machine, <c>localhost</c>, an IP address
	///     or a name. Not set, <see cref="System.Net.HttpListener" /> receives nothing and the application only sends.
	/// </summary>
	/// <example>
	///     <c>http://+:5080/</c>
	/// </example>
	public string? Binding
	{
		get;
		set
		{
			Infra.NotNull(value);

			field = value;
		}
	}

	/// <summary>
	///     The address under which senders reach this application: the targets of its sessions are built from it, and received
	///     events are matched against it. The default names no host, for an application that only sends.
	/// </summary>
	public string PublicBaseUrl
	{
		get;
		set
		{
			Infra.NotNull(value);

			field = value;
		}
	} = DefaultPublicBaseUrl;

	/// <summary>
	///     Accepts a received event whatever scheme, host and port its request has; the path still must match
	///     <see cref="PublicBaseUrl" />. For a server behind a proxy that ends TLS or changes the host. Off by default: then
	///     the
	///     whole address must match, and a web page that points its own host name at this server cannot send events.
	/// </summary>
	public bool AcceptAnyHost { get; set; }

	/// <summary>
	///     Whether no request can match: <see cref="PublicBaseUrl" /> still names no host, and the host of a request is
	///     checked.
	/// </summary>
	public bool RefusesEveryRequest => !AcceptAnyHost && PublicBaseUrl == DefaultPublicBaseUrl;

	/// <summary>The largest body of a received or sent event, in bytes; 0 is no limit.</summary>
	public long MaxMessageSize
	{
		get;
		set
		{
			Infra.RequiresNonNegative(value);

			field = value;
		}
	} = 0;

	/// <summary>How long an event that was sent waits for its answer.</summary>
	public TimeSpan Timeout
	{
		get;
		set
		{
			if (value < System.Threading.Timeout.InfiniteTimeSpan)
			{
				throw new ArgumentException(Res.Format(Resources.Exception_IsNotValidTimeoutValue, value), nameof(value));
			}

			field = value;
		}
	} = System.Threading.Timeout.InfiniteTimeSpan;
}
