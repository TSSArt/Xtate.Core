// Copyright © 2019-2027 Sergii Artemenko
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
	private readonly Uri[] _hostUris = [];

	public StateMachineInAnotherHostException() { }

	public StateMachineInAnotherHostException(string? message) : base(message) { }

	public StateMachineInAnotherHostException(string? message, Exception? innerException) : base(message, innerException) { }

	/// <param name="message">What is told to who brought the event.</param>
	/// <param name="hostUris">
	///     The base addresses at which the host that has the state machine takes events, one for each transport it has.
	/// </param>
	/// <param name="innerException">The refusal this one comes from.</param>
	public StateMachineInAnotherHostException(string? message, IReadOnlyList<Uri> hostUris, Exception? innerException = null) : base(message, innerException) => _hostUris = [.. hostUris];

	/// <summary>
	///     The address of the host that has the state machine in memory for the transport of <paramref name="scheme" />:
	///     who brought the event sends it, or its sender, there. <see langword="null" /> when that host has no such
	///     transport, or only that the state machine is not here is known.
	/// </summary>
	public Uri? GetHostUri(string scheme) => Array.Find(_hostUris, uri => string.Equals(uri.Scheme, scheme, StringComparison.OrdinalIgnoreCase));
}
