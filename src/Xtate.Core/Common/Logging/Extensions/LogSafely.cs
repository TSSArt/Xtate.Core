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

/// <summary>
///     For a record that must never change what the caller decides or books: a logger that throws at the call, or
///     returns a faulted task, is dropped. Use it where a failing log would turn a denial into an approval or lose a
///     booking (money and proofs), keep something running or somebody waiting, or report what is done already as failed;
///     everywhere else write the record plainly.
/// </summary>
public static class LogSafely
{
	/// <summary>Writes the record; whatever the logger throws, even at the call, is dropped.</summary>
	/// <param name="write">The call of the logger, as a delegate, so that a throw at the call is caught too.</param>
	public static async ValueTask Write(Func<ValueTask> write)
	{
		try
		{
			await write().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// There is nobody left to tell.
		}
	}
}
