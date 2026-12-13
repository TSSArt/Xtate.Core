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

using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Persistence.Services;

/// <summary>
///     A root state machine and the machines invoked below it, for one stay in memory. The tree is suspended as a whole.
///     <para>
///         It suspends itself when every machine has nothing to do for the idle time. That is done in two stages, since
///         the machines are asked one after another and an event may come meanwhile. Stage one: the tree settles, it
///         takes events only from its own machines and gives its delayed events away. Stage two: the machines are asked
///         again; if nothing happened in the tree since stage one began, it is closed for every event and suspended.
///         Otherwise it works on.
///     </para>
///     <para>
///         The tree takes no lock. The stage, the arriving events and the version are one word that changes in one step
///         (<see cref="State" />); its machines are one object that is replaced, not changed (<see cref="Members" />).
///     </para>
/// </summary>
/// <param name="root">The session of the root state machine, which is in the tree from the beginning.</param>
[InstantiatedByIoC]
public class StateMachineTree(SessionId root)
{
	private const int MachineCannotAnswerEventId = 15701;

	private const int HandOverFailedEventId = 15702;

	private const int SuspendGivenUpEventId = 15703;

	private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>The tree is suspended with the host while it is in memory; disposed when the tree ended.</summary>
	private readonly SuspendRegistration _hostSuspended;

	private readonly SuspendSignal _suspendSignal = new();

	/// <summary>Created when it is started first, and started again each time; disposed when the tree ended.</summary>
	private ITimer? _idleTimer;

	/// <summary>
	///     1 from the moment the idle timer is to be started until it fires. While it is 1, a change only notes its time
	///     (<see cref="_lastChange" />); the timer that fires too early for it is started again for the rest.
	/// </summary>
	private int _idleTimerArmed;

	/// <summary>The timestamp of the last thing that happened in the tree.</summary>
	private long _lastChange;

	private Members _members = new(ImmutableDictionary<SessionId, Machine>.Empty.Add(root, new Machine()), ImmutableStack<SessionId>.Empty);

	/// <summary>The value of a <see cref="State" />.</summary>
	private long _state;

	/// <summary>How long a tree stays in memory with no work; without it a tree is never suspended for having none.</summary>
	public required ISuspendOnIdleTimeout? SuspendOnIdleTimeout
	{
		[SetByIoC] init => IdleTimeout = value?.IdleTimeout ?? Timeout.InfiniteTimeSpan;
	}

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ILogger<StateMachineTree> Logger { private get; [SetByIoC] init; }

	/// <summary>The suspend signal of the host: the tree is suspended with the host, at once if the host is suspended already.</summary>
	public required IHostSuspendSignal HostSuspendSignal
	{
		[SetByIoC] init => _hostSuspended = value.Register(RequestSuspend);
	}

	/// <summary>The session of the root state machine: the tree is resumed by resuming it.</summary>
	public SessionId Root => root;

	/// <summary>
	///     How long the tree has nothing to do before it is suspended; <see cref="Timeout.InfiniteTimeSpan" /> when it
	///     never suspends itself.
	/// </summary>
	public TimeSpan IdleTimeout { get; private init; }

	private ImmutableDictionary<SessionId, Machine> InMemory => Volatile.Read(ref _members).InMemory;

	/// <summary>The suspend signal of the machines of this tree and of the services they invoke.</summary>
	public ISuspendSignal SuspendSignal => _suspendSignal;

	/// <summary>Whether the machines of the tree were told to suspend.</summary>
	public bool IsSuspendRequested => _suspendSignal.IsSuspendRequested;

	/// <summary>
	///     Completes when the last machine of the tree left the memory and that is known where it has to be: the sessions
	///     of the tree are free for a new stay.
	/// </summary>
	public Task Ended => _ended.Task;

	/// <summary>
	///     Whether the tree closed itself for having nothing to do. A tree that is suspended without it was told to
	///     suspend, ready or not.
	/// </summary>
	internal bool ClosedForIdleness => new State(Volatile.Read(ref _state)).Stage == Stage.Closed;

	/// <summary>The sessions of the machines of the tree that were suspended in this stay.</summary>
	internal IReadOnlyList<SessionId> SuspendedSessions => [.. Volatile.Read(ref _members).Suspended];

	/// <summary>Whether the session is in the tree: its machine is in memory, or was suspended in this stay.</summary>
	internal bool Contains(SessionId sessionId)
	{
		var members = Volatile.Read(ref _members);

		return members.InMemory.ContainsKey(sessionId) || members.Suspended.Contains(sessionId);
	}

	/// <returns><see langword="false" /> when the tree ended: nothing joins it any more.</returns>
	internal bool TryEnter(SessionId sessionId)
	{
		while (true)
		{
			var members = Volatile.Read(ref _members);

			if (members.Ended)
			{
				return false;
			}

			var entered = new Members(members.InMemory.Add(sessionId, new Machine()), members.Suspended);

			if (Interlocked.CompareExchange(ref _members, entered, members) == members)
			{
				// After the machine can be seen: who settles the tree either sees the machine or a newer version.
				Interlocked.Add(ref _state, State.Change);

				return true;
			}
		}
	}

	/// <summary>The machine left the memory and stays suspended: its session stays in the tree until the tree ended.</summary>
	/// <returns>
	///     <see langword="true" /> when it was the last machine: the tree ended, <see cref="MarkEnded" /> follows.
	/// </returns>
	internal bool LeaveSuspended(SessionId sessionId) => Leave(sessionId, suspended: true);

	/// <summary>The machine ended and left the memory: its session is not in the tree any more.</summary>
	/// <returns>
	///     <see langword="true" /> when it was the last machine: the tree ended, <see cref="MarkEnded" /> follows.
	/// </returns>
	internal bool LeaveEnded(SessionId sessionId) => Leave(sessionId, suspended: false);

	private bool Leave(SessionId sessionId, bool suspended)
	{
		while (true)
		{
			var members = Volatile.Read(ref _members);

			if (!members.InMemory.ContainsKey(sessionId))
			{
				return false;
			}

			var left = new Members(members.InMemory.Remove(sessionId), suspended ? members.Suspended.Push(sessionId) : members.Suspended);

			if (Interlocked.CompareExchange(ref _members, left, members) != members)
			{
				continue;
			}

			if (!left.Ended)
			{
				return false;
			}

			// The tree ended before the timer is taken: who starts the timer now sees the end (StartIdleTimer).
			Interlocked.Exchange(ref _idleTimer, value: null)?.Dispose();

			_hostSuspended.Dispose();

			return true;
		}
	}

	/// <summary>The tree ended, and that is known where it has to be: who waits for its end goes on.</summary>
	internal void MarkEnded() => _ended.TrySetResult();

	/// <summary>Tells the machines of the tree to suspend, ready or not, and does not wait for them.</summary>
	internal void RequestSuspend() => _suspendSignal.Suspend();

	/// <summary>
	///     A part of the machine of the session that has to agree before the machine leaves the memory: its queue, its
	///     controller. It is asked only once the machine is built (<see cref="MachineBuilt" />). The machine is being
	///     built, so it is in memory.
	/// </summary>
	internal void Join(SessionId sessionId, ISuspendReadiness part) => GetBeingBuilt(sessionId).Join(part);

	/// <summary>
	///     The delayed events of the machine of the session: the scheduler agrees before the machine leaves the memory,
	///     like any other part, and before that it gives its events away and takes back one whose time has come.
	/// </summary>
	internal void Join(SessionId sessionId, OnDemandEventScheduler delayedEvents) => GetBeingBuilt(sessionId).Join(delayedEvents);

	/// <summary>
	///     The machine of the session, which is being built: it entered the tree before anything of it was built, and
	///     does not leave it before its scope is gone.
	/// </summary>
	private Machine GetBeingBuilt(SessionId sessionId)
	{
		InMemory.TryGetValue(sessionId, out var machine);

		Infra.NotNull(machine);

		return machine;
	}

	/// <summary>
	///     The machine of the session is built: from now on the tree may ask it. A tree that was told to suspend has
	///     nothing to wait for; the machine acts on the signal when it registers (<see cref="ISuspendSignal.Register" />).
	/// </summary>
	internal void MachineBuilt(SessionId sessionId)
	{
		if (InMemory.TryGetValue(sessionId, out var machine))
		{
			machine.Built();
		}

		if (!IsSuspendRequested)
		{
			NoteActivity();
		}
	}

	/// <summary>
	///     Gives the delayed events of the machine of the session away: the machine is suspended without the tree having
	///     settled first.
	/// </summary>
	internal ValueTask HandOverDelayedEvents(SessionId sessionId) =>
		InMemory.TryGetValue(sessionId, out var machine) && machine.DelayedEvents is { } delayedEvents ? delayedEvents.HandOver() : default;

	/// <summary>
	///     Gives a delayed event back to the machine of the session that handed it over: its time has come, and the machine
	///     sends it.
	/// </summary>
	/// <exception cref="EventRefusedException">The machine is not built yet, or the tree was told to suspend.</exception>
	internal ValueTask ReturnDueEvent(SessionId sessionId, PersistedScheduledEvent scheduledEvent, CancellationToken token) =>
		InMemory.TryGetValue(sessionId, out var machine) && machine is { IsBuilt: true, DelayedEvents: { } delayedEvents }
			? delayedEvents.ReturnDueEvent(scheduledEvent, token)
			: throw new EventRefusedException(Resources.Exception_StateMachineIsNotInMemory);

	/// <summary>The machine of the session invoked a service that runs until <see cref="InvokeEnded" />.</summary>
	internal void InvokeStarted(SessionId sessionId, InvokeId invokeId, ISuspendReadiness invoke)
	{
		if (InMemory.TryGetValue(sessionId, out var machine))
		{
			machine.InvokeStarted(invokeId, invoke);
		}

		NoteActivity();
	}

	/// <summary>The invoked service ended, and has told the machine that invoked it.</summary>
	internal void InvokeEnded(SessionId sessionId, InvokeId invokeId)
	{
		if (InMemory.TryGetValue(sessionId, out var machine))
		{
			machine.InvokeEnded(invokeId);
		}

		NoteActivity();
	}

	/// <summary>
	///     Something happened in the tree: a machine began or stopped waiting, an event was scheduled, a service started
	///     or ended. The idle time of the tree starts anew.
	/// </summary>
	internal void NoteActivity()
	{
		Interlocked.Add(ref _state, State.Change);

		RestartIdleTime();
	}

	/// <summary>
	///     Notes the time and starts the idle timer if it does not run. The time is written before the timer is looked
	///     at, and <see cref="IdleTimeIsUp" /> reads them the other way round: one of the two sees the other.
	/// </summary>
	private void RestartIdleTime()
	{
		if (IdleTimeout == Timeout.InfiniteTimeSpan)
		{
			return;
		}

		Volatile.Write(ref _lastChange, TimeProvider.GetTimestamp());

		StartIdleTimer(IdleTimeout);
	}

	/// <summary>
	///     Only who sets <see cref="_idleTimerArmed" /> starts the timer, so one at a time. The timer of a tree that
	///     ended is not started: either <see cref="Leave" /> finds the new timer and disposes it, or the end is seen here.
	/// </summary>
	private void StartIdleTimer(TimeSpan dueTime)
	{
		if (Interlocked.CompareExchange(ref _idleTimerArmed, value: 1, comparand: 0) != 0)
		{
			return;
		}

		try
		{
			var timer = _idleTimer;

			if (timer is null)
			{
				timer = TimeProvider.CreateTimer(static tree => ((StateMachineTree)tree!).IdleTimeIsUp(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
				Interlocked.Exchange(ref _idleTimer, timer);

				if (Volatile.Read(ref _members).Ended)
				{
					timer.Dispose();

					return;
				}
			}

			timer.Change(dueTime, Timeout.InfiniteTimeSpan);
		}
		catch (ObjectDisposedException)
		{
			// The tree ended meanwhile.
		}
	}

	/// <summary>The idle timer fired: if something happened in the tree meanwhile, the rest of its idle time is waited for.</summary>
	private void IdleTimeIsUp()
	{
		Interlocked.Exchange(ref _idleTimerArmed, value: 0);

		var rest = IdleTimeout - TimeProvider.GetElapsedTime(Volatile.Read(ref _lastChange));

		// A timer counts in whole milliseconds: a shorter rest would fire at once, again and again.
		if (rest >= TimeSpan.FromMilliseconds(1))
		{
			StartIdleTimer(rest);
		}
		else
		{
			_ = SuspendIfIdle();
		}
	}

	/// <summary>
	///     An event comes for a machine of the tree. While the tree settles, only an event of its own machines is let
	///     in; once the tree is closed, none is.
	/// </summary>
	/// <param name="fromStateMachine">Whether the event was sent by a state machine or by its invoke: SCXML Event I/O.</param>
	/// <returns>
	///     <see langword="true" /> when the event is let in: <see cref="EventQueued" /> follows once it is in the queue.
	/// </returns>
	internal bool TryAdmitEvent(bool fromStateMachine)
	{
		while (true)
		{
			var state = new State(Volatile.Read(ref _state));

			if (state.Stage == Stage.Closed || (state.Stage == Stage.Settling && !fromStateMachine))
			{
				return false;
			}

			if (Interlocked.CompareExchange(ref _state, state.Value + State.EventAdmitted, state.Value) == state.Value)
			{
				return true;
			}
		}
	}

	/// <summary>The event that was let in is in the queue of its machine, or could not be put there.</summary>
	internal void EventQueued()
	{
		Interlocked.Add(ref _state, State.EventQueued);

		RestartIdleTime();
	}

	/// <summary>
	///     Whether the machine of the session may leave the memory: it is here, it has nothing to do itself, and so has
	///     everything it invokes.
	/// </summary>
	internal bool CanSuspend(SessionId sessionId) => InMemory.TryGetValue(sessionId, out var machine) && machine.CanSuspend();

	private async Task SuspendIfIdle()
	{
		State settled;

		try
		{
			if (IsSuspendRequested || !CanSuspend(root) || !TrySettle(out settled))
			{
				return;
			}
		}
		catch (Exception ex)
		{
			// A machine could not answer: the tree works on. Nobody waits for this task, so nothing leaves it.
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(
								Level.Error, MachineCannotAnswerEventId,
								$@"A state machine could not tell whether it can be suspended: the tree stays in memory. RootSessionId: [{root:@rootSessionId}].", ex)
							.ConfigureAwait(false);
			}

			return;
		}

		try
		{
			// Stage one. A machine that joins or is built after the tree began to settle makes a newer version.
			foreach (var pair in InMemory)
			{
				if (pair.Value.DelayedEvents is { } delayedEvents)
				{
					await delayedEvents.HandOver().ConfigureAwait(false);
				}
			}

			// Stage two.
			if (CanSuspend(root) && TryClose(settled))
			{
				RequestSuspend();

				return;
			}

			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(Level.Debug, SuspendGivenUpEventId, $@"Suspend of the idle tree is given up: it got work meanwhile. RootSessionId: [{root:@rootSessionId}].").ConfigureAwait(false);
			}
		}
		catch (Exception ex)
		{
			// The delayed events were not taken over, or a machine could not answer: the tree works on.
			if (Logger.IsEnabled(Level.Warning))
			{
				await Logger.Write(
								Level.Warning, HandOverFailedEventId,
								$@"Delayed events were not handed over (or not removed after it), or a state machine could not answer: the tree stays in memory. RootSessionId: [{root:@rootSessionId}].",
								ex)
							.ConfigureAwait(false);
			}
		}

		BackToWork(settled);
	}

	/// <summary>Begins stage one, if the tree works, was not told to suspend and no event is on its way into a queue.</summary>
	/// <param name="settled">The state stage one began with.</param>
	private bool TrySettle(out State settled)
	{
		while (true)
		{
			var state = new State(Volatile.Read(ref _state));

			if (state.Stage != Stage.Working || state.HasArrivingEvents || IsSuspendRequested)
			{
				settled = default;

				return false;
			}

			settled = state.With(Stage.Settling);

			if (Interlocked.CompareExchange(ref _state, settled.Value, state.Value) == state.Value)
			{
				return true;
			}
		}
	}

	/// <summary>
	///     Closes the tree for every event if nothing happened in it since it began to settle: whatever happens changes
	///     the state.
	/// </summary>
	private bool TryClose(State settled) => Interlocked.CompareExchange(ref _state, settled.With(Stage.Closed).Value, settled.Value) == settled.Value;

	/// <summary>
	///     The tree did not settle. If something happened in it since it began to settle, its idle time starts anew.
	///     Otherwise nothing would be different now, and the tree waits for something to happen.
	/// </summary>
	private void BackToWork(State settled)
	{
		while (true)
		{
			var state = new State(Volatile.Read(ref _state));

			if (state.Stage != Stage.Settling)
			{
				return;
			}

			if (Interlocked.CompareExchange(ref _state, state.With(Stage.Working).Value, state.Value) == state.Value)
			{
				if (state.Value != settled.Value)
				{
					NoteActivity();
				}

				return;
			}
		}
	}

	/// <summary>
	///     The stage of the tree, the events that were let in and are not in a queue yet, and a version that grows with
	///     everything that happens in the tree (what was true before may not be true after). They are one word, so they
	///     are read and changed together in one step, without a lock.
	/// </summary>
	private readonly struct State(long value)
	{
		private const int StageBits = 2;

		private const int ArrivingEventsBits = 20;

		private const long StageMask = (1L << StageBits) - 1;

		private const long ArrivingEvent = 1L << StageBits;

		private const long ArrivingEventsMask = ((1L << ArrivingEventsBits) - 1) << StageBits;

		/// <summary>Added to the value when something happened in the tree.</summary>
		public const long Change = 1L << (StageBits + ArrivingEventsBits);

		/// <summary>Added to the value when an event is let in.</summary>
		public const long EventAdmitted = Change + ArrivingEvent;

		/// <summary>Added to the value when the event that was let in is in its queue.</summary>
		public const long EventQueued = Change - ArrivingEvent;

		public long Value => value;

		public Stage Stage => (Stage)(value & StageMask);

		public bool HasArrivingEvents => (value & ArrivingEventsMask) != 0;

		public State With(Stage stage) => new((value & ~StageMask) | (long)stage);
	}

	private enum Stage
	{
		/// <summary>Every event is let in.</summary>
		Working,

		/// <summary>The tree may be idle: only an event of its own machines is let in.</summary>
		Settling,

		/// <summary>The tree is being suspended: no event is let in.</summary>
		Closed
	}

	/// <summary>
	///     The machines of the tree: those in memory, and the sessions of those that were suspended in this stay. A machine
	///     joins or leaves by replacing the whole in one step. With no machine in memory the tree ended, for good.
	/// </summary>
	private sealed class Members(ImmutableDictionary<SessionId, Machine> inMemory, ImmutableStack<SessionId> suspended)
	{
		public ImmutableDictionary<SessionId, Machine> InMemory => inMemory;

		public ImmutableStack<SessionId> Suspended => suspended;

		public bool Ended => inMemory.IsEmpty;
	}

	/// <summary>A machine of the tree that is in memory.</summary>
	private sealed class Machine
	{
		private volatile bool _built;

		private volatile OnDemandEventScheduler? _delayedEvents;

		/// <summary>The services the machine invoked and that have not ended. Replaced, not changed.</summary>
		private ImmutableDictionary<InvokeId, ISuspendReadiness> _invokes = ImmutableDictionary<InvokeId, ISuspendReadiness>.Empty;

		/// <summary>The parts of the machine that have to agree before it leaves the memory. Replaced, not changed.</summary>
		private ImmutableList<ISuspendReadiness> _parts = ImmutableList<ISuspendReadiness>.Empty;

		public bool IsBuilt => _built;

		public OnDemandEventScheduler? DelayedEvents => _delayedEvents;

		public void Join(ISuspendReadiness part) => ImmutableInterlocked.Update(ref _parts, static (parts, joined) => parts.Add(joined), part);

		public void Join(OnDemandEventScheduler delayedEvents)
		{
			_delayedEvents = delayedEvents;

			Join((ISuspendReadiness)delayedEvents);
		}

		public void Built() => _built = true;

		public void InvokeStarted(InvokeId invokeId, ISuspendReadiness invoke) =>
			ImmutableInterlocked.Update(ref _invokes, static (invokes, started) => invokes.SetItem(started.invokeId, started.invoke), (invokeId, invoke));

		public void InvokeEnded(InvokeId invokeId) => ImmutableInterlocked.TryRemove(ref _invokes, invokeId, out _);

		/// <summary>Whether the machine is built, every part of it has nothing to do, and so has everything it invokes.</summary>
		public bool CanSuspend()
		{
			if (!_built)
			{
				return false;
			}

			foreach (var part in Volatile.Read(ref _parts))
			{
				if (!part.CanSuspend())
				{
					return false;
				}
			}

			foreach (var invoke in Volatile.Read(ref _invokes))
			{
				if (!invoke.Value.CanSuspend())
				{
					return false;
				}
			}

			return true;
		}
	}
}
