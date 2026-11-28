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

namespace Xtate.Security;

/// <summary>What a state machine, and every service that works for it, is allowed to do.</summary>
[Flags]
public enum SecurityPermissions
{
	None = 0x0000_0000,

	/// <summary>Run blocking work on the I/O-bound threads (<see cref="Xtate.IoBoundTask.IIoBoundTask" />).</summary>
	RunIoBoundTasks = 0x0000_0001,

	/// <summary>
	///     Load a document from a location outside the process: a file or a web address (<c>file:</c>, <c>http:</c>,
	///     <c>https:</c>).
	/// </summary>
	LoadExternalResources = 0x0000_0002,

	/// <summary>
	///     Send an event through an I/O processor that leaves the process (the HTTP processor, a named pipe to another
	///     process).
	/// </summary>
	SendExternalEvents = 0x0000_0004,

	/// <summary>
	///     Send an event to a session of this process that is neither the sender itself nor its parent. (The sender itself,
	///     its
	///     parent and what it invokes need no permission.)
	/// </summary>
	SendEventsToSessions = 0x0000_0008,

	/// <summary>Invoke a service that calls the network for the state machine (the HTTP client, the SMTP client).</summary>
	InvokeNetworkServices = 0x0000_0010,

	/// <summary>
	///     Start another state machine (<c>&lt;start&gt;</c>). The started machine never gets more than the one that
	///     starts it has.
	/// </summary>
	StartStateMachines = 0x0000_0020,

	/// <summary>Destroy a state machine by its session id (<c>&lt;destroy&gt;</c>).</summary>
	DestroyStateMachines = 0x0000_0040,

	/// <summary>
	///     Give a state machine that it starts other host data than its own (<c>&lt;start hostDataExpr="…"&gt;</c>). Without
	///     it a
	///     started machine gets the host data of the starter unchanged.
	/// </summary>
	SetHostData = 0x0000_0080,

	/// <summary>
	///     Every permission, also one that is added later: a state machine persisted with all of them has the new one
	///     after a resume.
	/// </summary>
	All = 0x7FFF_FFFF
}
