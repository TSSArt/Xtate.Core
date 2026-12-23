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
using Xtate.StateMachine;

namespace Xtate.StateMachineHost.Services;

/// <summary>
///     The state machines in memory of this host, by session. The scope manager keeps it up to date, and
///     <see cref="IStateMachineDispatcher" /> reaches a state machine through it. The controllers stay here: they belong
///     to
///     the scopes of their state machines, and nobody gets one from this class. It starts nothing and asks nobody.
/// </summary>
[InstantiatedByIoC]
public class StateMachineCollection
{
	private readonly ExtDictionary<SessionId, IStateMachineController> _controllers = [];

	/// <summary>
	///     The state machine of the session is about to start: an event or a command for it waits until
	///     <see cref="SetController" />
	///     or <see cref="Unregister" />.
	/// </summary>
	public virtual void Register(SessionId sessionId)
	{
		var tryAddPending = _controllers.TryAddPending(sessionId);

		Infra.Assert(tryAddPending);
	}

	public void SetController(SessionId sessionId, IStateMachineController controller)
	{
		var tryAdd = _controllers.TryAdd(sessionId, controller);

		Infra.Assert(tryAdd);
	}

	public virtual void Unregister(SessionId sessionId) => _controllers.TryRemove(sessionId, out _);

	/// <summary>Gives the event to the state machine of the session. One that is being started is waited for.</summary>
	/// <returns><see langword="false" /> when no state machine of the session is in memory: nothing was done with the event.</returns>
	public async ValueTask<bool> TryDispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId, token).ConfigureAwait(false);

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

	/// <summary>Destroys the state machine of the session and waits until it ended. One that is being started is waited for.</summary>
	/// <returns><see langword="false" /> when no state machine of the session is in memory: nothing was destroyed.</returns>
	public async ValueTask<bool> TryDestroy(SessionId sessionId, Exception? reason)
	{
		var (found, controller) = await _controllers.TryGetValueAsync(sessionId).ConfigureAwait(false);

		if (!found)
		{
			return false;
		}

		await controller.Destroy(reason).ConfigureAwait(false);

		return true;
	}
}
