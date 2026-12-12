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
///     The state machine did not take the event: its tree is being suspended, or the host is and takes no tree. The
///     event is not lost with the machine, the sender still has it and sends it again later.
/// </summary>
[Serializable]
public class EventRefusedException : XtateException
{
	public EventRefusedException() { }

	public EventRefusedException(string? message) : base(message) { }

	public EventRefusedException(string? message, Exception? innerException) : base(message, innerException) { }
}
