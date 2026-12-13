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

namespace Xtate.IoProcessors.Http;

/// <summary>A request that carries an event, as any HTTP server received it.</summary>
public sealed class HttpEventRequest
{
	public required string Method { get; init; }

	/// <summary>The absolute address the sender used, with the query.</summary>
	public required Uri Url { get; init; }

	public required NameValueCollection Headers { get; init; }

	/// <summary><see langword="null" /> when the request has no body.</summary>
	public Stream? Body { get; init; }
}
