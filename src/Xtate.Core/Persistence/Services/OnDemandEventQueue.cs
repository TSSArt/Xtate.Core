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
using Xtate.IoC;
using Xtate.Scxml;
using Xtate.StateMachineHost;

namespace Xtate.Persistence.Services;

/// <summary>
///     The queue of a state machine in a tree that suspends itself: the tree decides whether an event is let in, and
///     the queue tells the tree whether its machine waits with nothing to read.
/// </summary>
[InstantiatedByIoC]
public class OnDemandEventQueue(ITransactionalStorage storage) : PersistedEventQueue(storage), INotifyStateChanged, ISuspendReadiness, IAsyncInitialization
{
	private volatile bool _waiting;

	public required IStateMachineSessionId StateMachineSessionId { private get; [SetByIoC] init; }

	/// <summary>The tree the machine entered before it was built; it is the same for the whole stay of the machine in memory.</summary>
	public required StateMachineTree StateMachineTree { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync()
	{
		StateMachineTree.Join(StateMachineSessionId.SessionId, this);

		return default;
	}

#endregion

#region Interface INotifyStateChanged

	public ValueTask OnChanged(StateMachineInterpreterState state)
	{
		SetWaiting(state == StateMachineInterpreterState.Waiting);

		return default;
	}

#endregion

#region Interface ISuspendReadiness

	/// <summary>Whether the machine waits for an event and none is in the queue.</summary>
	public bool CanSuspend() => _waiting && IsEmpty;

#endregion

	/// <exception cref="EventRefusedException">The tree of the machine is being suspended.</exception>
	public override async ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token)
	{
		var tree = StateMachineTree;

		if (!tree.TryAdmitEvent(incomingEvent.OriginType == Const.ScxmlIoProcessorId))
		{
			throw new EventRefusedException(Resources.Exception_StateMachineTreeIsBeingSuspended);
		}

		try
		{
			await base.Dispatch(incomingEvent, token).ConfigureAwait(false);
		}
		finally
		{
			tree.EventQueued();
		}
	}

	/// <summary>
	///     The machine stops waiting before the event leaves the queue, so the machine is never seen as waiting with an
	///     empty queue while it holds an event.
	/// </summary>
	public override bool TryReadEvent([MaybeNullWhen(false)] out IIncomingEvent incomingEvent)
	{
		var waited = _waiting;

		SetWaiting(false);

		if (base.TryReadEvent(out incomingEvent))
		{
			return true;
		}

		SetWaiting(waited);

		return false;
	}

	private void SetWaiting(bool waiting)
	{
		if (_waiting != waiting)
		{
			_waiting = waiting;

			StateMachineTree.NoteActivity();
		}
	}
}
