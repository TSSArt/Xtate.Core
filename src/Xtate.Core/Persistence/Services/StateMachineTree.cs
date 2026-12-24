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
///         Otherwise, it works on.
///     </para>
///     <para>
///         One lock guards everything the tree knows. Nothing outside the tree is called while it is held, but the timer
///         and the clock: the parts of the machines, their delayed events, the log and the signals may call the tree back.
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

	/// <summary>The machines in memory. With none the tree ended, for good. Its lock guards the fields below and the machines.</summary>
	private readonly Dictionary<SessionId, Machine> _machines = new() { { root, new Machine() } };

	private readonly SuspendSignal _suspendSignal = new();

	/// <summary>The sessions of the machines that were suspended in this stay.</summary>
	private readonly Stack<SessionId> _suspended = new();

	/// <summary>The events that were let in and are not in a queue yet.</summary>
	private int _arrivingEvents;

	/// <summary>Something happened in the tree since it began to settle: what was true then may not be true any more.</summary>
	private bool _changed;

	/// <summary>Created when it is started first, and started again each time; disposed when the tree ended.</summary>
	private ITimer? _idleTimer;

	/// <summary>
	///     While the idle timer runs, a change only notes its time (<see cref="_lastChange" />); the timer that fires too
	///     early for it is started again for the rest.
	/// </summary>
	private bool _idleTimerRuns;

	/// <summary>The timestamp of the last thing that happened in the tree.</summary>
	private long _lastChange;

	private Stage _stage;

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
	internal bool ClosedForIdleness
	{
		get
		{
			lock (_machines)
			{
				return _stage == Stage.Closed;
			}
		}
	}

	/// <summary>The sessions of the machines of the tree that were suspended in this stay.</summary>
	internal IReadOnlyList<SessionId> SuspendedSessions
	{
		get
		{
			lock (_machines)
			{
				return [.. _suspended];
			}
		}
	}

	/// <summary>Whether the session is in the tree: its machine is in memory, or was suspended in this stay.</summary>
	internal bool Contains(SessionId sessionId)
	{
		lock (_machines)
		{
			return _machines.ContainsKey(sessionId) || _suspended.Contains(sessionId);
		}
	}

	/// <returns><see langword="false" /> when the tree ended: nothing joins it any more.</returns>
	internal bool TryEnter(SessionId sessionId)
	{
		lock (_machines)
		{
			if (_machines.Count == 0)
			{
				return false;
			}

			_machines.Add(sessionId, new Machine());
			_changed = true;

			return true;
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
		ITimer? idleTimer;

		lock (_machines)
		{
			if (!_machines.Remove(sessionId))
			{
				return false;
			}

			if (suspended)
			{
				_suspended.Push(sessionId);
			}

			if (_machines.Count > 0)
			{
				return false;
			}

			// The tree ended: its timer is not started any more (StartIdleTimer).
			idleTimer = _idleTimer;
			_idleTimer = null;
		}

		idleTimer?.Dispose();
		_hostSuspended.Dispose();

		return true;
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
	internal void Join(SessionId sessionId, ISuspendReadiness part)
	{
		lock (_machines)
		{
			GetBeingBuilt(sessionId).Parts.Add(part);
		}
	}

	/// <summary>
	///     The delayed events of the machine of the session: the scheduler agrees before the machine leaves the memory,
	///     like any other part, and before that it gives its events away and takes back one whose time has come.
	/// </summary>
	internal void Join(SessionId sessionId, OnDemandEventScheduler delayedEvents)
	{
		lock (_machines)
		{
			var machine = GetBeingBuilt(sessionId);

			machine.DelayedEvents = delayedEvents;
			machine.Parts.Add(delayedEvents);
		}
	}

	/// <summary>
	///     The machine of the session, which is being built: it entered the tree before anything of it was built, and
	///     does not leave it before its scope is gone. Called under the lock.
	/// </summary>
	private Machine GetBeingBuilt(SessionId sessionId)
	{
		_machines.TryGetValue(sessionId, out var machine);

		Infra.NotNull(machine);

		return machine;
	}

	/// <summary>
	///     The machine of the session is built: from now on the tree may ask it. A tree that was told to suspend has
	///     nothing to wait for; the machine acts on the signal when it registers (<see cref="ISuspendSignal.Register" />).
	/// </summary>
	internal void MachineBuilt(SessionId sessionId)
	{
		lock (_machines)
		{
			if (_machines.TryGetValue(sessionId, out var machine))
			{
				machine.IsBuilt = true;
			}

			if (!IsSuspendRequested)
			{
				Changed();
			}
		}
	}

	/// <summary>
	///     Gives the delayed events of the machine of the session away: the machine is suspended without the tree having
	///     settled first.
	/// </summary>
	internal ValueTask HandOverDelayedEvents(SessionId sessionId)
	{
		OnDemandEventScheduler? delayedEvents;

		lock (_machines)
		{
			delayedEvents = _machines.TryGetValue(sessionId, out var machine) ? machine.DelayedEvents : null;
		}

		return delayedEvents?.HandOver() ?? default;
	}

	/// <summary>
	///     Gives a delayed event back to the machine of the session that handed it over: its time has come, and the machine
	///     sends it.
	/// </summary>
	/// <exception cref="EventRefusedException">The machine is not built yet, or the tree was told to suspend.</exception>
	internal ValueTask ReturnDueEvent(SessionId sessionId, PersistedScheduledEvent scheduledEvent, CancellationToken token)
	{
		OnDemandEventScheduler? delayedEvents;

		lock (_machines)
		{
			delayedEvents = _machines.TryGetValue(sessionId, out var machine) && machine.IsBuilt ? machine.DelayedEvents : null;
		}

		return delayedEvents?.ReturnDueEvent(scheduledEvent, token) ?? throw new EventRefusedException(Resources.Exception_StateMachineIsNotInMemory);
	}

	/// <summary>The machine of the session invoked a service that runs until <see cref="InvokeEnded" />.</summary>
	internal void InvokeStarted(SessionId sessionId, InvokeId invokeId, ISuspendReadiness invoke)
	{
		lock (_machines)
		{
			if (_machines.TryGetValue(sessionId, out var machine))
			{
				machine.Invokes[invokeId] = invoke;
			}

			Changed();
		}
	}

	/// <summary>The invoked service ended, and has told the machine that invoked it.</summary>
	internal void InvokeEnded(SessionId sessionId, InvokeId invokeId)
	{
		lock (_machines)
		{
			if (_machines.TryGetValue(sessionId, out var machine))
			{
				machine.Invokes.Remove(invokeId);
			}

			Changed();
		}
	}

	/// <summary>
	///     Something happened in the tree: a machine began or stopped waiting, an event was scheduled, a service started
	///     or ended. The idle time of the tree starts anew.
	/// </summary>
	internal void NoteActivity()
	{
		lock (_machines)
		{
			Changed();
		}
	}

	/// <summary>Called under the lock.</summary>
	private void Changed()
	{
		_changed = true;

		if (IdleTimeout == Timeout.InfiniteTimeSpan)
		{
			return;
		}

		_lastChange = TimeProvider.GetTimestamp();

		if (!_idleTimerRuns)
		{
			StartIdleTimer(IdleTimeout);
		}
	}

	/// <summary>Called under the lock. The timer of a tree that ended is not started.</summary>
	private void StartIdleTimer(TimeSpan dueTime)
	{
		if (_machines.Count == 0)
		{
			return;
		}

		_idleTimer ??= TimeProvider.CreateTimer(static tree => ((StateMachineTree)tree!).IdleTimeIsUp(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

		// Set first: a timer that fires at once clears it.
		_idleTimerRuns = true;
		_idleTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
	}

	/// <summary>The idle timer fired: if something happened in the tree meanwhile, the rest of its idle time is waited for.</summary>
	private void IdleTimeIsUp()
	{
		lock (_machines)
		{
			_idleTimerRuns = false;

			var rest = IdleTimeout - TimeProvider.GetElapsedTime(_lastChange);

			// A timer counts in whole milliseconds: a shorter rest would fire at once, again and again.
			if (rest >= TimeSpan.FromMilliseconds(1))
			{
				StartIdleTimer(rest);

				return;
			}
		}

		_ = SuspendIfIdle();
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
		lock (_machines)
		{
			if (_stage == Stage.Closed || (_stage == Stage.Settling && !fromStateMachine))
			{
				return false;
			}

			_arrivingEvents++;
			_changed = true;

			return true;
		}
	}

	/// <summary>The event that was let in is in the queue of its machine, or could not be put there.</summary>
	internal void EventQueued()
	{
		lock (_machines)
		{
			_arrivingEvents--;

			Changed();
		}
	}

	/// <summary>
	///     Whether the machine of the session may leave the memory: it is here, it has nothing to do itself, and so has
	///     everything it invokes.
	/// </summary>
	internal bool CanSuspend(SessionId sessionId)
	{
		ISuspendReadiness[] parts;

		lock (_machines)
		{
			if (!_machines.TryGetValue(sessionId, out var machine) || !machine.IsBuilt)
			{
				return false;
			}

			parts = [.. machine.Parts, .. machine.Invokes.Values];
		}

		return Array.TrueForAll(parts, static part => part.CanSuspend());
	}

	private async Task SuspendIfIdle()
	{
		try
		{
			if (IsSuspendRequested || !CanSuspend(root) || !TrySettle())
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
			// Stage one. A machine that joins or is built meanwhile is a change: the tree does not close.
			foreach (var delayedEvents in GetDelayedEvents())
			{
				await delayedEvents.HandOver().ConfigureAwait(false);
			}

			// Stage two.
			if (CanSuspend(root) && TryClose())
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

		BackToWork();
	}

	/// <summary>The delayed events of every machine in memory.</summary>
	private OnDemandEventScheduler[] GetDelayedEvents()
	{
		lock (_machines)
		{
			return [.. _machines.Values.Select(static machine => machine.DelayedEvents).OfType<OnDemandEventScheduler>()];
		}
	}

	/// <summary>Begins stage one, if the tree works, was not told to suspend and no event is on its way into a queue.</summary>
	private bool TrySettle()
	{
		lock (_machines)
		{
			if (_stage != Stage.Working || _arrivingEvents > 0 || IsSuspendRequested)
			{
				return false;
			}

			_stage = Stage.Settling;
			_changed = false;

			return true;
		}
	}

	/// <summary>Closes the tree for every event if nothing happened in it since it began to settle.</summary>
	private bool TryClose()
	{
		lock (_machines)
		{
			if (_changed)
			{
				return false;
			}

			_stage = Stage.Closed;

			return true;
		}
	}

	/// <summary>
	///     The tree did not settle. If something happened in it since it began to settle, its idle time starts anew.
	///     Otherwise, nothing would be different now, and the tree waits for something to happen.
	/// </summary>
	private void BackToWork()
	{
		lock (_machines)
		{
			if (_stage != Stage.Settling)
			{
				return;
			}

			_stage = Stage.Working;

			if (_changed)
			{
				Changed();
			}
		}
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

	/// <summary>A machine of the tree that is in memory; read and changed under the lock of the tree.</summary>
	private sealed class Machine
	{
		public bool IsBuilt { get; set; }

		public OnDemandEventScheduler? DelayedEvents { get; set; }

		/// <summary>The services the machine invoked and that have not ended.</summary>
		public Dictionary<InvokeId, ISuspendReadiness> Invokes { get; } = [];

		/// <summary>The parts of the machine that have to agree before it leaves the memory.</summary>
		public List<ISuspendReadiness> Parts { get; } = [];
	}
}
