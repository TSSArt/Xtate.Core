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
using Xtate.ResourceLoaders.Internal;

namespace Xtate.IoProcessors.Http.Internal;

/// <summary>
///     The body of a request of <see cref="HttpListener" />. A read of it does not end with a token, so the request is
///     aborted when the listener stops while a read waits: the client gets no answer then.
/// </summary>
internal sealed class HttpListenerBodyStream(HttpListenerContext context, CancellationToken stopToken) : DelegatedStream(context.Request.InputStream)
{
	private readonly CancellationToken _stopToken = stopToken;

	private volatile bool _isAborted;

	/// <summary>Whether the request was aborted: there is nobody to answer.</summary>
	public bool IsAborted => _isAborted;

	public override async Task<int> ReadAsync(byte[] buffer,
											  int offset,
											  int count,
											  CancellationToken token)
	{
		using var registration = _stopToken.Register(Abort);

		return await base.ReadAsync(buffer, offset, count, token).ConfigureAwait(false);
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
	{
		using var registration = _stopToken.Register(Abort);

		return await base.ReadAsync(buffer, token).ConfigureAwait(false);
	}

	private void Abort()
	{
		_isAborted = true;

		context.Response.Abort();
	}
}
