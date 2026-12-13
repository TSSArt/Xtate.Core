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

namespace Xtate.Logging.Extensions;

public static class UriLoggingExtensions
{
	/// <summary>
	///     The URI as it may be written to the log: without user information and query, which often carry credentials or
	///     tokens. The fragment stays: it is the address in targets such as <c>#_parent</c>.
	/// </summary>
	public static string ToLogString(this Uri uri)
	{
		if (uri.IsAbsoluteUri)
		{
			return uri.GetComponents(UriComponents.AbsoluteUri & ~(UriComponents.UserInfo | UriComponents.Query), UriFormat.UriEscaped);
		}

		var value = uri.OriginalString;
		var fragment = value.IndexOf('#');
		var pathAndQuery = fragment >= 0 ? value[..fragment] : value;
		var query = pathAndQuery.IndexOf('?');

		return query >= 0 ? value[..query] + value[pathAndQuery.Length..] : value;
	}
}
