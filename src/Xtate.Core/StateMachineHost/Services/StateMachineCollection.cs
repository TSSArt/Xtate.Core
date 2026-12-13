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
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

public class StateMachineCollection : IStateMachineCollection
{
	private const int DestroyOfAbsentEventId = 14601;

	private readonly ExtDictionary<SessionId, IStateMachineController> _controllers = [];

	public required ILogger<StateMachineCollection> LoggerBase { private get; [SetByIoC] init; }

	public required IDeadLetterQueue<IStateMachineCollection> DeadLetterQueue { private get; [SetByIoC] init; }

#region Interface IStateMachineCollection

	public virtual async ValueTask Dispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		if (!await TryDispatch(sessionId, incomingEvent, token).ConfigureAwait(false))
		{
			await DispatchToAbsent(sessionId, incomingEvent, token).ConfigureAwait(false);
		}
	}

	public virtual async ValueTask Destroy(SessionId sessionId, Exception? reason)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId).ConfigureAwait(false);

		if (found)
		{
			await controller.Destroy(reason).ConfigureAwait(false);
		}
		else
		{
			await LoggerBase.Write(Level.Debug, DestroyOfAbsentEventId, $@"No state machine runs to destroy. SessionId: [{sessionId:@sessionId}]").ConfigureAwait(false);
		}
	}

	public virtual void Register(SessionId sessionId)
	{
		var tryAddPending = _controllers.TryAddPending(sessionId);

		Infra.Assert(tryAddPending);
	}

	public virtual void SetController(SessionId sessionId, IStateMachineController controller)
	{
		var tryAdd = _controllers.TryAdd(sessionId, controller);

		Infra.Assert(tryAdd);
	}

	public virtual void Unregister(SessionId sessionId) => _controllers.TryRemove(sessionId, out _);

#endregion

	/// <summary>Gives the event to the state machine of the session, when it is in memory.</summary>
	/// <returns><see langword="false" /> when no state machine of the session is in memory: nothing was done with the event.</returns>
	protected async ValueTask<bool> TryDispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId).ConfigureAwait(false);

		if (!found)
		{
			return false;
		}

		if (incomingEvent is not IncomingEvent)
		{
			incomingEvent = new IncomingEvent(incomingEvent);
		}

		await controller.Dispatch(incomingEvent, token).ConfigureAwait(false);

		return true;
	}

	/// <summary>The event is for a session whose state machine is not in memory: by default it goes to the dead letters.</summary>
	protected virtual ValueTask DispatchToAbsent(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token) => DeadLetterQueue.Enqueue(sessionId, incomingEvent);
}
