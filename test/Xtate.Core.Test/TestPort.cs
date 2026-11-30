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
using System.Net.Sockets;
using System.Threading;

namespace Xtate.Core.Test;

/// <summary>
///     Ports for the servers of the tests. A port is given once in a run, and lies below the dynamic ports of the system,
///     so neither a parallel test nor an outgoing connection takes it before the server of the test starts.
/// </summary>
internal static class TestPort
{
	private const int First = 20000;

	private const int Count = 12000;

	private static int _last = new Random().Next(Count);

	public static int Next()
	{
		for (var attempt = 0; attempt < Count; attempt++)
		{
			var port = First + Interlocked.Increment(ref _last) % Count;

			if (IsFree(port))
			{
				return port;
			}
		}

		throw new InvalidOperationException("No free port.");
	}

	private static bool IsFree(int port)
	{
		var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };

		try
		{
			listener.Start();

			return true;
		}
		catch (SocketException)
		{
			return false;
		}
		finally
		{
			listener.Stop();
		}
	}
}
