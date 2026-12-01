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
			var timer = new OneShotTimer(_timers, _now + dueTime, callback, state);
			_timers.Add(timer);

			return timer;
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

	private sealed class OneShotTimer(
		List<OneShotTimer> timers,
		DateTimeOffset deadline,
		TimerCallback callback,
		object? state) : ITimer
	{
		public DateTimeOffset Deadline => deadline;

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
			lock (timers)
			{
				timers.Remove(this);
			}
		}

	#endregion

	#region Interface ITimer

		public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException("Scheduler timers are armed once.");

	#endregion

		public void Fire() => callback(state);
	}
}
