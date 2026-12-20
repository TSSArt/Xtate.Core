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

using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Persistence.Services;

/// <summary>
///     The delayed events of a state machine in a tree that suspends itself. Before the tree is suspended they are
///     given to <see cref="ISuspendedEventScheduler" />, which says when they are due from then on, whether the tree is
///     suspended after that or works on. The scheduler tells the tree whether an event is due within the idle time of the
///     tree.
/// </summary>
[InstantiatedByIoC]
public class OnDemandEventScheduler : PersistedEventScheduler, ISuspendReadiness
{
	private const int HandedOverEventId = 15811;

	/// <summary>Held by the hand-over, by an event whose time has come while it is decided who sends it, and by a cancel.</summary>
	private readonly SemaphoreSlim _handOverLock = new(initialCount: 1, maxCount: 1);

	/// <summary>The events the tree let in: they left the scheduler and are not sent yet. Replaced, not changed.</summary>
	private ImmutableHashSet<ScheduledEvent> _onTheirWay = ImmutableHashSet<ScheduledEvent>.Empty;

	/// <summary>The events that are not sent yet: they wait for their time, or for the hand-over. Replaced, not changed.</summary>
	private ImmutableHashSet<PersistedScheduledEvent> _waiting = ImmutableHashSet<PersistedScheduledEvent>.Empty;

	public required ISuspendedEventScheduler SuspendedEventScheduler { private get; [SetByIoC] init; }

	/// <summary>Not <c>Logger</c>: that is the property of the base class PersistedEventScheduler.</summary>
	public required ILogger<OnDemandEventScheduler> LoggerOnDemand { private get; [SetByIoC] init; }

	public required IStateMachineSessionId StateMachineSessionId { private get; [SetByIoC] init; }

	/// <summary>The tree the machine entered before it was built; it is the same for the whole stay of the machine in memory.</summary>
	public required StateMachineTree StateMachineTree { private get; [SetByIoC] init; }

#region Interface ISuspendReadiness

	/// <summary>Whether no event is to be sent within the idle time of the tree.</summary>
	public virtual bool CanSuspend() => !HasEventDueWithin(StateMachineTree.IdleTimeout);

#endregion

	/// <summary>The events that are kept are scheduled again; then the scheduler is a part of the machine in its tree.</summary>
	protected override async ValueTask Init()
	{
		await base.Init().ConfigureAwait(false);

		StateMachineTree.Join(StateMachineSessionId.SessionId, this);
	}

	private bool HasEventDueWithin(TimeSpan time)
	{
		var until = TimeProvider.GetUtcNow().UtcDateTime + time;

		foreach (var scheduledEvent in Volatile.Read(ref _waiting))
		{
			if (scheduledEvent.FireOn <= until)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	///     Every event that is not sent yet goes to <see cref="ISuspendedEventScheduler" />, and only then leaves this
	///     scheduler and the storage of the machine. If the hand-over fails, the events stay here and are sent in time.
	/// </summary>
	public virtual async ValueTask HandOver()
	{
		var handedOver = 0;

		await _handOverLock.WaitAsync().ConfigureAwait(false);

		try
		{
			PersistedScheduledEvent[] scheduledEvents = [.. Volatile.Read(ref _waiting)];

			if (scheduledEvents.Length == 0)
			{
				return;
			}

			await SuspendedEventScheduler.TakeOver(StateMachineSessionId.SessionId, scheduledEvents).ConfigureAwait(false);

			ImmutableInterlocked.Update(ref _waiting, static (waiting, handedOver) => waiting.Except(handedOver), scheduledEvents);

			handedOver = scheduledEvents.Length;

			try
			{
				await RemoveEvents(scheduledEvents, CancellationToken.None).ConfigureAwait(false);
			}
			finally
			{
				// They are sent by the other scheduler now: here their wait ends.
				foreach (var scheduledEvent in scheduledEvents)
				{
					await scheduledEvent.CancelAsync().ConfigureAwait(false);
				}
			}
		}
		finally
		{
			_handOverLock.Release();
		}

		if (LoggerOnDemand.IsEnabled(Level.Debug))
		{
			await LoggerOnDemand.Write(Level.Debug, HandedOverEventId, $@"Delayed events are handed over. SessionId: [{StateMachineSessionId.SessionId:@sessionId}], Events: [{handedOver:@events}].")
								.ConfigureAwait(false);
		}
	}

	public override async ValueTask ScheduleEvent(IRouterEvent routerEvent, CancellationToken token)
	{
		await base.ScheduleEvent(routerEvent, token).ConfigureAwait(false);

		StateMachineTree.NoteActivity();
	}

	/// <summary>
	///     Takes back an event that was handed over and whose time has come: it is sent from here, as one that was never
	///     handed over. A tree that was told to suspend takes nothing back: the event stays where it is kept.
	/// </summary>
	/// <exception cref="EventRefusedException">The tree of the machine was told to suspend.</exception>
	public async ValueTask ReturnDueEvent(PersistedScheduledEvent scheduledEvent, CancellationToken token)
	{
		await _handOverLock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			if (StateMachineTree.IsSuspendRequested)
			{
				throw new EventRefusedException(Resources.Exception_StateMachineTreeIsBeingSuspended);
			}

			await ScheduleEvent(scheduledEvent, token).ConfigureAwait(false);
		}
		finally
		{
			_handOverLock.Release();
		}
	}

	/// <summary>
	///     The events with the id may have been handed over: they are cancelled there first, after a hand-over that runs
	///     now and before one of them is taken back, and then here.
	/// </summary>
	public override async ValueTask CancelEvent(SendId sendId, CancellationToken token)
	{
		await _handOverLock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			await SuspendedEventScheduler.CancelEvent(StateMachineSessionId.SessionId, sendId).ConfigureAwait(false);

			await base.CancelEvent(sendId, token).ConfigureAwait(false);
		}
		finally
		{
			_handOverLock.Release();
		}
	}

	protected override async Task WaitForDispatch(ScheduledEvent scheduledEvent)
	{
		try
		{
			await base.WaitForDispatch(scheduledEvent).ConfigureAwait(false);
		}
		catch
		{
			Arrived(scheduledEvent);

			throw;
		}
	}

	protected override async ValueTask DispatchEvent(ScheduledEvent scheduledEvent)
	{
		try
		{
			await base.DispatchEvent(scheduledEvent).ConfigureAwait(false);
		}
		finally
		{
			Arrived(scheduledEvent);
		}
	}

	/// <summary>
	///     When the time of the event has come, the tree decides whether the event is still sent from here. From that
	///     moment until it is sent, the tree counts it as an event that arrives, so the tree is not suspended meanwhile.
	///     An event that was handed over, or that the tree does not let in any more, is not sent here: it waits until it
	///     is cancelled after its hand-over.
	/// </summary>
	protected override async Task WaitForTime(PersistedScheduledEvent scheduledEvent)
	{
		ImmutableInterlocked.Update(ref _waiting, static (waiting, added) => waiting.Add(added), scheduledEvent);

		try
		{
			await base.WaitForTime(scheduledEvent).ConfigureAwait(false);

			await _handOverLock.WaitAsync(scheduledEvent.CancellationToken).ConfigureAwait(false);

			try
			{
				// Only the hand-over takes an event that waits away, and it does not run now. Once the tree let the event in,
				// the tree is not suspended, so the event may be in neither set for a moment.
				if (Volatile.Read(ref _waiting).Contains(scheduledEvent) && !StateMachineTree.IsSuspendRequested && StateMachineTree.TryAdmitEvent(fromStateMachine: true))
				{
					Remove(ref _waiting, scheduledEvent);
					ImmutableInterlocked.Update(ref _onTheirWay, static (onTheirWay, added) => onTheirWay.Add(added), (ScheduledEvent)scheduledEvent);

					return;
				}
			}
			finally
			{
				_handOverLock.Release();
			}

			await Task.Delay(Timeout.InfiniteTimeSpan, scheduledEvent.CancellationToken).ConfigureAwait(false);
		}
		catch
		{
			// Cancelled, by the machine or after the hand-over: nothing is left to send or to hand over.
			Remove(ref _waiting, scheduledEvent);

			throw;
		}
	}

	/// <summary>The event the tree let in was sent, or it will not be.</summary>
	private void Arrived(ScheduledEvent scheduledEvent)
	{
		if (Remove(ref _onTheirWay, scheduledEvent))
		{
			StateMachineTree.EventQueued();
		}
	}

	/// <returns><see langword="true" /> when the event was in the set: for one caller only.</returns>
	private static bool Remove<T>(ref ImmutableHashSet<T> scheduledEvents, T scheduledEvent) where T : ScheduledEvent =>
		ImmutableInterlocked.Update(ref scheduledEvents, static (events, removed) => events.Remove(removed), scheduledEvent);
}
