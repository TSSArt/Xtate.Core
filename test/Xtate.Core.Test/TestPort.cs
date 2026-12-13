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
///     so neither a parallel test nor an outgoing connection takes it before the server of the test starts. Each test
///     process has a block of ports of its own: <c>HttpListener</c> shares a port between processes without an error, and
///     then the server of one process answers the requests of another.
/// </summary>
internal static class TestPort
{
	private const int First = 20000;

	private const int BlockSize = 500;

	private const int BlockCount = 24;

	/// <summary>Listens at the first port of the block until the process ends, which keeps other processes out of the block.</summary>
	private static readonly TcpListener Block = TakeBlock();

	private static int _last;

	public static int Next()
	{
		var first = ((IPEndPoint)Block.LocalEndpoint).Port + 1;

		for (var attempt = 1; attempt < BlockSize; attempt++)
		{
			var port = first + Interlocked.Increment(ref _last) % (BlockSize - 1);

			if (TryListen(port) is { } listener)
			{
				listener.Stop();

				return port;
			}
		}

		throw new InvalidOperationException("No free port.");
	}

	private static TcpListener TakeBlock()
	{
		for (var block = 0; block < BlockCount; block++)
		{
			if (TryListen(First + block * BlockSize) is { } listener)
			{
				return listener;
			}
		}

		throw new InvalidOperationException("No free block of ports.");
	}

	private static TcpListener? TryListen(int port)
	{
		var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };

		try
		{
			listener.Start();

			return listener;
		}
		catch (SocketException)
		{
			listener.Stop();

			return null;
		}
	}
}
