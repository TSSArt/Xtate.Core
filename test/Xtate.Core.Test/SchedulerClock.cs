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

using System.Threading;

namespace Xtate.Core.Test;

/// <summary>Controls the one-shot timers used by the event schedulers on all Core test targets.</summary>
internal sealed class SchedulerClock : TimeProvider
{
	private readonly List<OneShotTimer> _timers = [];

	private DateTimeOffset _now = new(year: 2026, month: 1, day: 1, hour: 0, minute: 0, second: 0, TimeSpan.Zero);

	private TaskCompletionSource? _timerDue;

	private TimeSpan _timerDueWithin;

	/// <summary>The timers that wait for their time: started, and neither fired nor disposed since.</summary>
	public int PendingTimers
	{
		get
		{
			lock (_timers)
			{
				return _timers.Count;
			}
		}
	}

	/// <summary>How many timers were created so far.</summary>
	public int CreatedTimers { get; private set; }

	public override long TimestampFrequency => TimeSpan.TicksPerSecond;

	public override long GetTimestamp() => GetUtcNow().UtcTicks;

	public override DateTimeOffset GetUtcNow()
	{
		lock (_timers)
		{
			return _now;
		}
	}

	public override ITimer CreateTimer(TimerCallback callback,
									   object? state,
									   TimeSpan dueTime,
									   TimeSpan period)
	{
		if (period != Timeout.InfiniteTimeSpan)
		{
			throw new NotSupportedException("The scheduler clock supports one-shot timers only.");
		}

		lock (_timers)
		{
			var timer = new OneShotTimer(this, callback, state);
			CreatedTimers++;
			Start(timer, dueTime);

			return timer;
		}
	}

	/// <summary>Called under the lock. A timer that is started again waits for its new time only.</summary>
	private void Start(OneShotTimer timer, TimeSpan dueTime)
	{
		_timers.Remove(timer);

		if (dueTime == Timeout.InfiniteTimeSpan)
		{
			return;
		}

		// As every timer of .NET: it counts its milliseconds in 32 bits.
		if (dueTime.TotalMilliseconds > uint.MaxValue - 1)
		{
			throw new ArgumentOutOfRangeException(nameof(dueTime));
		}

		timer.Deadline = _now + dueTime;
		_timers.Add(timer);

		if (_timerDue is { } timerDue && timer.Deadline <= _now + _timerDueWithin)
		{
			_timerDue = null;
			timerDue.SetResult();
		}
	}

	/// <summary>
	///     Lets the time pass, <paramref name="step" /> at once and only when a timer is due within it, until
	///     <paramref name="task" /> completed. Nothing is waited for but the task and the next timer.
	/// </summary>
	public async Task AdvanceUntil(Task task, TimeSpan step)
	{
		while (!task.IsCompleted)
		{
			await Task.WhenAny(task, TimerDueWithin(step));

			if (!task.IsCompleted)
			{
				Advance(step);
			}
		}
	}

	private Task TimerDueWithin(TimeSpan time)
	{
		lock (_timers)
		{
			if (_timers.Any(timer => timer.Deadline <= _now + time))
			{
				return Task.CompletedTask;
			}

			_timerDueWithin = time;
			_timerDue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			return _timerDue.Task;
		}
	}

	public void Advance(TimeSpan elapsed)
	{
		OneShotTimer[] expired;

		lock (_timers)
		{
			_now += elapsed;
			expired = _timers.Where(timer => timer.Deadline <= _now).ToArray();
			_timers.RemoveAll(timer => timer.Deadline <= _now);
		}

		foreach (var timer in expired)
		{
			timer.Fire();
		}
	}

	private sealed class OneShotTimer(SchedulerClock clock, TimerCallback callback, object? state) : ITimer
	{
		private bool _disposed;

		public DateTimeOffset Deadline { get; set; }

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync()
		{
			Dispose();

			return ValueTask.CompletedTask;
		}

	#endregion

	#region Interface IDisposable

		public void Dispose()
		{
			lock (clock._timers)
			{
				_disposed = true;
				clock._timers.Remove(this);
			}
		}

	#endregion

	#region Interface ITimer

		public bool Change(TimeSpan dueTime, TimeSpan period)
		{
			if (period != Timeout.InfiniteTimeSpan)
			{
				throw new NotSupportedException("The scheduler clock supports one-shot timers only.");
			}

			lock (clock._timers)
			{
				if (_disposed)
				{
					return false;
				}

				clock.Start(this, dueTime);

				return true;
			}
		}

	#endregion

		public void Fire() => callback(state);
	}
}
