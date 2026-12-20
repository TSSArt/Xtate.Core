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

using Xtate.DataModel;
using Xtate.Logging;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

/// <summary>
///     Delivers to the state machines in memory, and decides what happens when the state machine is not in memory: a
///     derived
///     class of a host that keeps its state machines decides otherwise.
/// </summary>
public class StateMachineDispatcher : IStateMachineDispatcher
{
	private const int DestroyOfAbsentEventId = 14601;

	public required ILogger<StateMachineDispatcher> LoggerBase { private get; [SetByIoC] init; }

	public required StateMachineCollection StateMachineCollection { protected get; [SetByIoC] init; }

	public required IDeadLetterQueue<IStateMachineDispatcher> DeadLetterQueue { private get; [SetByIoC] init; }

#region Interface IStateMachineDispatcher

	public virtual async ValueTask Dispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		if (!await StateMachineCollection.TryDispatch(sessionId, incomingEvent, token).ConfigureAwait(false))
		{
			await DispatchToAbsent(sessionId, incomingEvent, token).ConfigureAwait(false);
		}
	}

	public virtual async ValueTask Destroy(SessionId sessionId, Exception? reason)
	{
		if (!await StateMachineCollection.TryDestroy(sessionId, reason).ConfigureAwait(false))
		{
			await LoggerBase.Write(Level.Debug, DestroyOfAbsentEventId, $@"No state machine runs to destroy. SessionId: [{sessionId:@sessionId}]").ConfigureAwait(false);
		}
	}

#endregion

	/// <summary>The event is for a session whose state machine is not in memory: by default it goes to the dead letters.</summary>
	protected virtual ValueTask DispatchToAbsent(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token) => DeadLetterQueue.Enqueue(sessionId, incomingEvent);
}
