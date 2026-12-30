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

using Xtate.StateMachineHost;

namespace Xtate.Persistence;

/// <summary>
///     The storage is not given out: a storage that several hosts share lets only the host that has the state machine
///     in memory read and write what the machine keeps, and it is another host.
/// </summary>
[Serializable]
public class StorageLockedException : PersistenceException
{
	public StorageLockedException() { }

	public StorageLockedException(string? message) : base(message) { }

	public StorageLockedException(string? message, Exception? innerException) : base(message, innerException) { }

	public StorageLockedException(string? message, Uri? hostUri, Exception? innerException = null) : base(message, innerException) => HostUri = hostUri;

	/// <summary>The address of the host that has the state machine in memory, when the storage tells it.</summary>
	public Uri? HostUri { get; }

	/// <summary>
	///     Whether the storage refused what a running state machine keeps: its check point, or a delayed event or an invoke
	///     that it starts. That a machine it sends to is in another host is not that.
	/// </summary>
	internal static bool IsCauseOf(Exception? exception)
	{
		for (var ex = exception; ex is not null and not StateMachineInAnotherHostException; ex = ex.InnerException)
		{
			if (ex is StorageLockedException)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>What it means for whoever needs the state machine: it is in memory of another host.</summary>
	internal StateMachineInAnotherHostException ToInAnotherHost() => new(Resources.Exception_StateMachineIsInAnotherHost, HostUri is { } hostUri ? [hostUri] : [], this);
}
