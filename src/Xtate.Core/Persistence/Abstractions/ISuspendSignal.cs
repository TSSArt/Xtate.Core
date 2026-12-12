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

namespace Xtate.Persistence;

/// <summary>
///     Tells the state machines, and the services they invoke, that they are to suspend: those of the host, or those of
///     one tree of state machines.
/// </summary>
public interface ISuspendSignal
{
	/// <summary>Whether the signal was given: it stays given.</summary>
	bool IsSuspendRequested { get; }

	/// <summary>
	///     Calls the action when the signal is given, or at once when it was given already: the signal is not missed
	///     between asking and registering. Disposing the registration ends it.
	/// </summary>
	SuspendRegistration Register(Action action);
}
