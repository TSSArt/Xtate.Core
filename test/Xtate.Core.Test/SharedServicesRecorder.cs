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

using Xtate.IoC;
using Xtate.Persistence;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test;

/// <summary>
///     Records what the host tells the directory and the scheduler that several hosts share: which state machines were
///     claimed and ended, which trees were suspended, and what the suspended state machines handed over.
/// </summary>
internal sealed class SharedServicesRecorder : IStateMachineDirectory, ISuspendedEventScheduler
{
	private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly List<(SessionId SessionId, SendId SendId)> _cancelledSends = [];

	private readonly List<(SessionId RootSessionId, SessionId SessionId)> _claimed = [];

	private readonly List<SessionId> _ended = [];

	private readonly TaskCompletionSource _endedAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly List<SessionId> _eventsDropped = [];

	private readonly List<string> _log = [];

	private readonly TaskCompletionSource _refused = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly List<SessionId> _refusedInvoked = [];

	private readonly TaskCompletionSource _rootsAskedReached = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly List<(SessionId SessionId, PersistedScheduledEvent Event)> _scheduled = [];

	private readonly TaskCompletionSource _suspendedAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly List<(SessionId RootSessionId, IReadOnlyList<SessionId> SessionIds, bool Idle)> _suspendedTrees = [];

	private readonly TaskCompletionSource _takenOver = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private TaskCompletionSource? _endedHeld;

	private TaskCompletionSource? _held;

	private TaskCompletionSource? _rootHeld;

	private int _rootsAsked;

	private int _rootsAwaited;

	private TaskCompletionSource? _suspendedHeld;

	/// <summary>Completes when it was told that a tree is suspended, answered or not.</summary>
	public Task SuspendedAsked => _suspendedAsked.Task;

	/// <summary>The sessions whose state machines are not let into this host: they are in memory of another one.</summary>
	public HashSet<SessionId> InAnotherHost { get; } = [];

	/// <summary>While set, a state machine that is not the root of its tree is not taken note of: the call fails.</summary>
	public bool RefusesInvoked { get; set; }

	/// <summary>The sessions of the invoked state machines whose claim failed.</summary>
	public IReadOnlyList<SessionId> RefusedInvoked
	{
		get
		{
			lock (_scheduled)
			{
				return [.. _refusedInvoked];
			}
		}
	}

	/// <summary>While set, a claim is not answered at once, as a service that is far away.</summary>
	public bool AnswersLater { get; set; }

	/// <summary>Completes when it was told that a state machine ended, answered or not.</summary>
	public Task EndedAsked => _endedAsked.Task;

	/// <summary>Called when a state machine is claimed, before the answer.</summary>
	public Action<SessionId>? OnClaim { get; set; }

	/// <summary>While set, the events are not taken over: the hand-over fails.</summary>
	public bool Refuses { get; set; }

	/// <summary>Completes when events were given to it, taken over or not.</summary>
	public Task Asked => _asked.Task;

	/// <summary>Completes when events were taken over: <see cref="ScheduledBy" /> gives them.</summary>
	public Task TakenOver => _takenOver.Task;

	/// <summary>Completes when events were refused.</summary>
	public Task Refused => _refused.Task;

	/// <summary>
	///     The claims (<c>claimed:session</c>), the suspends of trees (<c>suspended:root</c>) and the failed resumes
	///     (<c>resume-failed:root</c>, <c>nothing-kept:root</c>) in the order they were told.
	/// </summary>
	public IReadOnlyList<string> Log
	{
		get
		{
			lock (_scheduled)
			{
				return [.. _log];
			}
		}
	}

#region Interface IStateMachineDirectory

	public IAsyncEnumerable<SessionId> ReadLostTrees() => AsyncSequence.Of<SessionId>();

	public IAsyncEnumerable<SessionId> ReadUnfinishedTrees() => AsyncSequence.Of<SessionId>();

	public async ValueTask MachineEnded(SessionId sessionId)
	{
		_endedAsked.TrySetResult();

		if (_endedHeld is { } held)
		{
			await held.Task;
		}

		lock (_scheduled)
		{
			_ended.Add(sessionId);
		}
	}

	public async ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle)
	{
		_suspendedAsked.TrySetResult();

		if (_suspendedHeld is { } held)
		{
			await held.Task;
		}

		lock (_scheduled)
		{
			_suspendedTrees.Add((rootSessionId, [.. sessionIds], idle));
			_log.Add($"suspended:{rootSessionId.Value}");
		}
	}

	public ValueTask ResumeFailed(SessionId rootSessionId, bool nothingKept)
	{
		lock (_scheduled)
		{
			_log.Add($"{(nothingKept ? "nothing-kept" : "resume-failed")}:{rootSessionId.Value}");
		}

		return default;
	}

	public async ValueTask<SessionId?> FindRoot(SessionId sessionId)
	{
		lock (_scheduled)
		{
			if (++_rootsAsked == _rootsAwaited)
			{
				_rootsAskedReached.TrySetResult();
			}
		}

		if (_rootHeld is { } held)
		{
			await held.Task;
		}

		lock (_scheduled)
		{
			if (InAnotherHost.Contains(sessionId))
			{
				throw new StateMachineInAnotherHostException("The state machine is in memory of another host.");
			}

			return IsKnown(sessionId) ? _claimed.FindLast(entry => entry.SessionId == sessionId).RootSessionId : null;
		}
	}

	public async ValueTask<bool> Claim(SessionId rootSessionId, SessionId sessionId)
	{
		OnClaim?.Invoke(sessionId);

		if (AnswersLater)
		{
			await Task.Yield();
		}

		lock (_scheduled)
		{
			if (RefusesInvoked && rootSessionId != sessionId)
			{
				_refusedInvoked.Add(sessionId);

				throw new InvalidOperationException("The service cannot be reached.");
			}

			if (InAnotherHost.Contains(sessionId))
			{
				throw new StateMachineInAnotherHostException("The state machine is in memory of another host.");
			}

			var isKnown = IsKnown(rootSessionId);

			_claimed.Add((rootSessionId, sessionId));
			_log.Add($"claimed:{sessionId.Value}");

			return isKnown;
		}
	}

#endregion

#region Interface ISuspendedEventScheduler

	public async IAsyncEnumerable<DueEvent> ReadDueEvents()
	{
		await Task.CompletedTask;

		yield break;
	}

	public ValueTask CompleteEvent(DueEvent dueEvent) => default;

	public async ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents)
	{
		_asked.TrySetResult();

		if (_held is { } held)
		{
			await held.Task;
		}

		if (Refuses)
		{
			_refused.TrySetResult();

			throw new InvalidOperationException("The events are refused.");
		}

		lock (_scheduled)
		{
			foreach (var scheduledEvent in scheduledEvents)
			{
				_scheduled.Add((sessionId, scheduledEvent));
			}
		}

		_takenOver.TrySetResult();
	}

	public ValueTask CancelEvent(SessionId sessionId, SendId sendId)
	{
		lock (_scheduled)
		{
			_cancelledSends.Add((sessionId, sendId));
		}

		return default;
	}

	ValueTask ISuspendedEventScheduler.MachineEnded(SessionId sessionId)
	{
		lock (_scheduled)
		{
			_eventsDropped.Add(sessionId);
		}

		return default;
	}

#endregion

	/// <summary>Registers the recorder as the directory and the scheduler of the host.</summary>
	public void AddTo(IServiceCollection services)
	{
		services.AddConstant<IStateMachineDirectory>(this);
		services.AddConstant<ISuspendedEventScheduler>(this);
	}

	/// <summary>The times the scheduler was told that the state machine of the session ended.</summary>
	public int EventsDroppedFor(SessionId sessionId)
	{
		lock (_scheduled)
		{
			return _eventsDropped.Count(dropped => dropped == sessionId);
		}
	}

	/// <summary>From now on it answers that a tree is suspended only after <see cref="ReleaseSuspended" />.</summary>
	public void HoldSuspended() => _suspendedHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	public void ReleaseSuspended() => _suspendedHeld?.SetResult();

	/// <summary>From now on the root of a session is told only after <see cref="ReleaseRoot" />.</summary>
	/// <summary>Every state machine was claimed with its root; one that ended is not known any more.</summary>
	private bool IsKnown(SessionId sessionId) => _claimed.Exists(entry => entry.SessionId == sessionId) && !_ended.Contains(sessionId);

	public void HoldRoot() => _rootHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	public void ReleaseRoot() => _rootHeld?.SetResult();

	/// <summary>From now on it knows that a state machine ended only after <see cref="ReleaseEnded" />.</summary>
	public void HoldEnded() => _endedHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	public void ReleaseEnded() => _endedHeld?.SetResult();

	/// <summary>Completes when it was asked for the root of a session this many times, from now on.</summary>
	public Task RootAsked(int times)
	{
		lock (_scheduled)
		{
			_rootsAwaited = _rootsAsked + times;
		}

		return _rootsAskedReached.Task;
	}

	/// <summary>The events given to it from now on are taken over only after <see cref="Release" />.</summary>
	public void Hold() => _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	public void Release() => _held?.SetResult();

	/// <summary>The roots the state machine of the session was claimed with, for every time it started.</summary>
	public IReadOnlyList<SessionId> ClaimedIn(SessionId sessionId)
	{
		lock (_scheduled)
		{
			return [.. _claimed.Where(entry => entry.SessionId == sessionId).Select(entry => entry.RootSessionId)];
		}
	}

	/// <summary>The sessions of the state machines that were claimed in the tree of the root, in the order they started.</summary>
	public IReadOnlyList<SessionId> ClaimedInTreeOf(SessionId rootSessionId)
	{
		lock (_scheduled)
		{
			return [.. _claimed.Where(entry => entry.RootSessionId == rootSessionId).Select(entry => entry.SessionId)];
		}
	}

	/// <summary>Whether the tree of the root had nothing to do, for every time it was suspended.</summary>
	public IReadOnlyList<bool> IdleOfSuspended(SessionId rootSessionId)
	{
		lock (_scheduled)
		{
			return [.. _suspendedTrees.Where(entry => entry.RootSessionId == rootSessionId).Select(entry => entry.Idle)];
		}
	}

	/// <summary>The sends the session cancelled.</summary>
	public IReadOnlyList<SendId> SendsCancelledBy(SessionId sessionId)
	{
		lock (_scheduled)
		{
			return [.. _cancelledSends.Where(entry => entry.SessionId == sessionId).Select(entry => entry.SendId)];
		}
	}

	/// <summary>The machines the tree of the root was suspended with, for every time it was suspended.</summary>
	public IReadOnlyList<IReadOnlyList<SessionId>> TreesSuspendedWith(SessionId rootSessionId)
	{
		lock (_scheduled)
		{
			return [.. _suspendedTrees.Where(entry => entry.RootSessionId == rootSessionId).Select(entry => entry.SessionIds)];
		}
	}

	public IReadOnlyList<PersistedScheduledEvent> ScheduledBy(SessionId sessionId)
	{
		lock (_scheduled)
		{
			return [.. _scheduled.Where(entry => entry.SessionId == sessionId).Select(entry => entry.Event)];
		}
	}

	/// <summary>The times the directory was told that the state machine of the session ended.</summary>
	public int MachineEndedCount(SessionId sessionId)
	{
		lock (_scheduled)
		{
			return _ended.Count(ended => ended == sessionId);
		}
	}
}
