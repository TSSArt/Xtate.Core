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
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedEventScheduler : InProcEventScheduler, IAsyncInitialization
{
	private const int EventKey = 3;

	private const int ScheduledRecordKey = 4;

	private readonly AsyncInit<PersistedEventScheduler> _init = new(scheduler => scheduler.Init());

	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_init);

#endregion

	public override async ValueTask ScheduleEvent(IRouterEvent routerEvent, CancellationToken token)
	{
		if (routerEvent is not PersistedScheduledEvent scheduledEvent)
		{
			scheduledEvent = new PersistedScheduledEvent(routerEvent, TimeProvider.GetUtcNow());
		}

		await AddEvent(scheduledEvent, token).ConfigureAwait(false);

		await base.ScheduleEvent(scheduledEvent, token).ConfigureAwait(false);
	}

	protected override async ValueTask CancelScheduledEvents(IReadOnlyList<ScheduledEvent> scheduledEvents, CancellationToken token)
	{
		try
		{
			await RemoveEvents(scheduledEvents.Cast<PersistedScheduledEvent>(), token).ConfigureAwait(false);
		}
		finally
		{
			await base.CancelScheduledEvents(scheduledEvents, token).ConfigureAwait(false);
		}
	}

	/// <summary>Reads the events that are kept and schedules them again.</summary>
	protected virtual async ValueTask Init()
	{
		var records = new HashSet<int>();
		foreach (var (number, type, record) in _log.Read())
		{
			switch ((RecordType)type)
			{
				case RecordType.Scheduled:
					records.Add(number);

					break;

				case RecordType.Removed:
					records.Remove(record.GetInt32(ScheduledRecordKey));

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		var events = new List<PersistedScheduledEvent>(records.Count);

		foreach (var number in records)
		{
			events.Add(new PersistedScheduledEvent(_log[number].Nested(EventKey)) { RefId = number });
		}

		await _log.Compact(events.Count, () =>
										 {
											 foreach (var scheduledEvent in events)
											 {
												 AppendScheduled(scheduledEvent);
											 }
										 }).ConfigureAwait(false);

		foreach (var scheduledEvent in events)
		{
			await base.ScheduleEvent(scheduledEvent, CancellationToken.None).ConfigureAwait(false);
		}
	}

	protected override async Task WaitForDispatch(ScheduledEvent scheduledEvent)
	{
		var persistedEvent = (PersistedScheduledEvent)scheduledEvent;

		await WaitForTime(persistedEvent).ConfigureAwait(false);

		await RemoveEvents([persistedEvent], CancellationToken.None).ConfigureAwait(false);
	}

	/// <summary>Waits until the time of the event has come. After it the event leaves the storage and is sent.</summary>
	protected virtual async Task WaitForTime(PersistedScheduledEvent scheduledEvent)
	{
		var delay = scheduledEvent.FireOn - TimeProvider.GetUtcNow().UtcDateTime;

		if (delay > TimeSpan.Zero)
		{
			await Task.Delay(delay, TimeProvider, scheduledEvent.CancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>The event is kept in the record with its number (<see cref="PersistedScheduledEvent.RefId" />).</summary>
	private void AppendScheduled(PersistedScheduledEvent scheduledEvent)
	{
		scheduledEvent.RefId = _log.Count;
		scheduledEvent.Store(_log.Append((int)RecordType.Scheduled).Nested(EventKey));
	}

	private async ValueTask AddEvent(PersistedScheduledEvent scheduledEvent, CancellationToken token)
	{
		await _lock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			AppendScheduled(scheduledEvent);

			await _log.Commit().ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>Removes the events from the storage: they are not scheduled again when the state machine is resumed.</summary>
	protected async ValueTask RemoveEvents(IEnumerable<PersistedScheduledEvent> scheduledEventList, CancellationToken token)
	{
		await _lock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			foreach (var scheduledEvent in scheduledEventList)
			{
				_log.Append((int)RecordType.Removed).Add(ScheduledRecordKey, scheduledEvent.RefId);
			}

			await _log.Commit().ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	private enum RecordType
	{
		Scheduled = 1,

		Removed = 2
	}
}
