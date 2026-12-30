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
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>
///     Delivers events in a host that keeps its state machines in memory only while they have work. An event for a state
///     machine that is not in memory resumes the tree of the machine first
///     (<see cref="IOnDemandStateMachineScopeManager" />). An event that comes just when the tree suspends itself waits
///     until the tree left the memory, and resumes it. An event for a session that is in no known tree goes to the dead
///     letters, as an event for a session that never was.
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineDispatcher : StateMachineDispatcher
{
	private const int EventWaitsEventId = 15621;

	public required IOnDemandStateMachineScopeManager ScopeManager { private get; [SetByIoC] init; }

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	public required StateMachineTreeCollection StateMachineTreeCollection { private get; [SetByIoC] init; }

	public required ILogger<OnDemandStateMachineDispatcher> Logger { private get; [SetByIoC] init; }

	/// <summary>
	///     A tree that closed itself had nothing to do, so its end waits for no sender, and the sender may wait for that
	///     end. The exception is an invoke of the state machine: it is a part of the tree, and the end of the tree waits for
	///     it. A tree that was told to suspend may have a machine that waits for the sender. Both are refused at once.
	/// </summary>
	/// <exception cref="EventRefusedException">
	///     The tree of the state machine is being suspended with the host, or on demand, or the event is of an invoke of a
	///     tree that suspends itself: the sender sends the event again.
	/// </exception>
	/// <exception cref="StateMachineInAnotherHostException">
	///     The state machine is in memory of another host, also when this one has not stopped its own copy yet: the event
	///     belongs there.
	/// </exception>
	public override async ValueTask Dispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		while (true)
		{
			// Found first: when the event is refused, the tree may be gone already.
			var tree = StateMachineTreeCollection.Find(sessionId);

			try
			{
				await base.Dispatch(sessionId, incomingEvent, token).ConfigureAwait(false);

				return;
			}
			catch (EventRefusedException) when (tree is { ClosedForIdleness: true } && incomingEvent.InvokeId is null)
			{
				if (Logger.IsEnabled(Level.Debug))
				{
					await Logger.Write(
									Level.Debug, EventWaitsEventId,
									$@"The tree of the state machine is just suspending itself: the event waits and resumes it. SessionId: [{sessionId:@sessionId}], EventName: [{incomingEvent.Name:@eventName}].")
								.ConfigureAwait(false);
				}
			}
			catch (StorageLockedException) when (tree is not null)
			{
				// The copy of the machine in this host is a stale one: it could not keep the event.
				tree.RequestSuspend();

				// The directory tells where the machine is, with all addresses of that host. When it is in no host, this
				// one takes the event as soon as the stale copy is gone.
				await StateMachineDirectory.FindRoot(sessionId).ConfigureAwait(false);

				throw new EventRefusedException(Resources.Exception_StateMachineTreeIsBeingSuspended);
			}

			await tree.Ended.WaitAsync(token).ConfigureAwait(false);
		}
	}

	/// <exception cref="EventRefusedException">
	///     The host is being suspended and resumes nothing, or the state machine is not in memory yet, though its root is:
	///     the sender sends the event again.
	/// </exception>
	/// <exception cref="StateMachineInAnotherHostException">
	///     The tree of the state machine is in memory of another host: the event belongs there.
	/// </exception>
	protected override async ValueTask DispatchToAbsent(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token)
	{
		if (!await ScopeManager.ResumeTree(sessionId).ConfigureAwait(false))
		{
			await base.DispatchToAbsent(sessionId, incomingEvent, token).ConfigureAwait(false);

			return;
		}

		if (!await StateMachineCollection.TryDispatch(sessionId, incomingEvent, token).ConfigureAwait(false))
		{
			throw new EventRefusedException(Resources.Exception_StateMachineIsNotInMemory);
		}
	}
}
