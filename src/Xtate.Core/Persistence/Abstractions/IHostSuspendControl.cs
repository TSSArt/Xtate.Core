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
///     Suspends the host: every state machine of the host is suspended. Who is to suspend listens to
///     <see cref="ISuspendSignal" />.
/// </summary>
public interface IHostSuspendControl
{
	/// <summary>
	///     Gives the suspend signal of the host. It stays given: a state machine started later is suspended as soon as it
	///     waits for an event, and with on-demand persistence a root is not started at all.
	/// </summary>
	void Suspend();
}
