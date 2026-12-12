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

namespace Xtate.StateMachineHost;

/// <summary>
///     The state machine is not started in this host: it is in memory of another one. Nothing of it was touched here.
///     Whoever brought the event that needed the machine sends it to that host, or tells the sender to.
/// </summary>
[Serializable]
public class StateMachineInAnotherHostException : XtateException
{
	public StateMachineInAnotherHostException() { }

	public StateMachineInAnotherHostException(string? message) : base(message) { }

	public StateMachineInAnotherHostException(string? message, Exception? innerException) : base(message, innerException) { }

	public StateMachineInAnotherHostException(string? message, Uri? hostUri, Exception? innerException = null) : base(message, innerException) => HostUri = hostUri;

	/// <summary>
	///     The address of the host that has the state machine in memory, when it is known: who brought the event sends
	///     the sender there. Without it only that the state machine is not here is known.
	/// </summary>
	public Uri? HostUri { get; }
}
