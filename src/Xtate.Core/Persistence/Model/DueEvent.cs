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

using Xtate.StateMachine;

namespace Xtate.Persistence;

/// <summary>An event <see cref="ISuspendedEventScheduler" /> keeps whose time has come.</summary>
/// <param name="SessionId">The session of the state machine that handed the event over and sends it.</param>
/// <param name="Event">The event.</param>
/// <param name="Token">
///     Cancelled when the event is not to be sent any more: its state machine cancelled it or ended, or the host is
///     suspended or gone and leaves the event to the next one.
/// </param>
public sealed record DueEvent(SessionId SessionId, PersistedScheduledEvent Event, CancellationToken Token);
