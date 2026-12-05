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
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

public class StateMachineCollection : IStateMachineCollection
{
	private readonly ExtDictionary<SessionId, IStateMachineController> _controllers = [];

	public required IDeadLetterQueue<IStateMachineCollection> DeadLetterQueue { private get; [SetByIoC] init; }

#region Interface IStateMachineCollection

	public virtual async ValueTask Dispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId).ConfigureAwait(false);

		if (found)
		{
			if (incomingEvent is not IncomingEvent)
			{
				incomingEvent = new IncomingEvent(incomingEvent);
			}

			await controller.Dispatch(incomingEvent, token).ConfigureAwait(false);
		}
		else
		{
			await DeadLetterQueue.Enqueue(sessionId, incomingEvent).ConfigureAwait(false);
		}
	}

	public virtual async ValueTask Destroy(SessionId sessionId, Exception? reason)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId).ConfigureAwait(false);

		if (found)
		{
			await controller.Destroy(reason).ConfigureAwait(false);
		}
	}

	public virtual async ValueTask DestroyInvoked(SessionId parentSessionId, SessionId sessionId)
	{
		var (_, parent) = await _controllers.TryGetValueAsync(parentSessionId).ConfigureAwait(false);

		await Destroy(sessionId, parent?.DestroyReason).ConfigureAwait(false);
	}

	public virtual async ValueTask<TResult> UpdateRuntimeDataProperty<TResult>(SessionId sessionId, string property, Func<DataModelValue, (DataModelValue Value, TResult Result)> update)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId).ConfigureAwait(false);

		if (!found)
		{
			throw new KeyNotFoundException(Res.Format(Resources.Exception_KeyNotFound, sessionId));
		}

		return await controller.UpdateRuntimeDataProperty(property, update).ConfigureAwait(false);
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
}
