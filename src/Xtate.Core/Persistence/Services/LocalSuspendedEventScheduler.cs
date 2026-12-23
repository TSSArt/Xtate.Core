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

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

/// <summary>
///     The scheduler of a host that shares its state machines with no other host: the host is its own
///     <see cref="ISuspendedEventScheduler" />. It keeps the delayed events the state machines handed over in the storage
///     of the host, so they outlive the process.
///     <para>
///         When the time of a kept event has come, the event is one of <see cref="ReadDueEvents" />. It leaves the storage
///         only when it is completed: an event that the host did not complete is due again when the next host starts.
///     </para>
/// </summary>
[InstantiatedByIoC]
public class LocalSuspendedEventScheduler : ISuspendedEventScheduler, IAsyncInitialization, IDisposable
{
	private const int WaitFailedEventId = 15101;

	private const int RemoveFailedEventId = 15102;

	private const int SessionKey = 1;

	private const int EventKey = 2;

	private const int RecordKey = 3;

	private const int LoadedEventId = 15106;

	private const int DueAgainEventId = 15107;

	/// <summary>The events whose time has come and that the host did not read yet.</summary>
	private readonly Channel<DueEvent> _dueEvents = Channel.CreateUnbounded<DueEvent>();

	/// <summary>Ended before <see cref="_stop" /> is disposed: the host signal does not cancel it after that.</summary>
	private readonly SuspendRegistration _hostSuspended;

	private readonly AsyncInit<LocalSuspendedEventScheduler> _init = new(scheduler => scheduler.Init());

	/// <summary>
	///     The due events a host read and did not complete yet. The reader that comes next, the host that starts next in
	///     this process, gets them again. Held under <see cref="_lock" />.
	/// </summary>
	private readonly HashSet<DueEvent> _handedOut = [];

	/// <summary>
	///     The delayed events that were handed over and are not completed yet: those of each state machine by the record they
	///     are kept in. A state machine is in it from its first hand-over, before that waits for <see cref="_lock" />, until
	///     it ends: one that is not in it has nothing to remove and does not wait for the others. Only whether it is in it
	///     is read without the lock.
	/// </summary>
	private readonly ConcurrentDictionary<SessionId, Dictionary<int, KeptEvent>> _keptEvents = new();

	/// <summary>
	///     Held by every call that changes what is kept: the records are written in the order of the calls. The state
	///     machines of every tree wait for it.
	/// </summary>
	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	/// <summary>Cancelled when the host is suspended or gone: no kept event is due any more, all stay in the storage.</summary>
	private readonly CancellationTokenSource _stop = new();

	private bool _disposed;

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	/// <summary>The suspend signal of the host: for a host that is suspended no kept event is due.</summary>
	public required IHostSuspendSignal HostSuspendSignal
	{
		[SetByIoC] init => _hostSuspended = value.Register(Stop);
	}

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required ILogger<LocalSuspendedEventScheduler> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_init);

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface ISuspendedEventScheduler

	public IAsyncEnumerable<DueEvent> ReadDueEvents() => ReadDue();

	public async ValueTask CompleteEvent(DueEvent dueEvent)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			await Remove(dueEvent.SessionId, RecordsOf(dueEvent.SessionId, keptEvent => keptEvent == dueEvent)).ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	public async ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents)
	{
		// The machine may end while its events are written: its end has to see that there is something to wait for.
		_keptEvents.GetOrAdd(sessionId, static _ => []);

		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var first = _log.Count;

			foreach (var scheduledEvent in scheduledEvents)
			{
				AppendScheduled(sessionId, scheduledEvent);
			}

			await _log.Commit().ConfigureAwait(false);

			// The events given here belong to the scheduler of the machine, which ends their wait: this one keeps its own.
			for (var record = first; record < _log.Count; record++)
			{
				Keep(record, sessionId, new PersistedScheduledEvent(_log[record].Nested(EventKey)));
			}
		}
		finally
		{
			_lock.Release();
		}
	}

	public async ValueTask CancelEvent(SessionId sessionId, SendId sendId)
	{
		if (!_keptEvents.ContainsKey(sessionId))
		{
			return;
		}

		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			await Remove(sessionId, RecordsOf(sessionId, keptEvent => keptEvent.Event.SendId == sendId)).ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>
	///     The events of the machine are not sent any more, whether that is written down or not: an event that is left in
	///     the storage is dropped when its time has come, since the directory does not know its machine then.
	/// </summary>
	public async ValueTask MachineEnded(SessionId sessionId)
	{
		if (!_keptEvents.ContainsKey(sessionId))
		{
			return;
		}

		try
		{
			await _lock.WaitAsync().ConfigureAwait(false);

			try
			{
				var records = RecordsOf(sessionId, static _ => true);

				Drop(sessionId, records);
				_keptEvents.TryRemove(sessionId, out _);
				AppendRemoved(records);

				await _log.Commit().ConfigureAwait(false);
			}
			finally
			{
				_lock.Release();
			}
		}
		catch (Exception ex)
		{
			if (Logger.IsEnabled(Level.Warning))
			{
				await Logger.Write(Level.Warning, RemoveFailedEventId, $@"Error on removing kept events of ended state machine. SessionId: [{sessionId:@sessionId}].", ex).ConfigureAwait(false);
			}
		}
	}

#endregion

	protected virtual void Dispose(bool disposing)
	{
		if (disposing && !_disposed)
		{
			_disposed = true;
			_hostSuspended.Dispose();
			Stop();
			_stop.Dispose();
		}
	}

	private void Stop()
	{
		_stop.Cancel();
		_dueEvents.Writer.TryComplete();
	}

	/// <summary>
	///     The events a reader before got and did not complete come first: the host that read them is gone. Each event is
	///     given to one reader once.
	/// </summary>
	private async IAsyncEnumerable<DueEvent> ReadDue([EnumeratorCancellation] CancellationToken token = default)
	{
		int dueAgain;

		await _lock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			dueAgain = _handedOut.Count;

			foreach (var dueEvent in _handedOut)
			{
				_dueEvents.Writer.TryWrite(dueEvent);
			}

			_handedOut.Clear();
		}
		finally
		{
			_lock.Release();
		}

		if (dueAgain > 0)
		{
			await Logger.Write(Level.Info, DueAgainEventId, $@"Due events a host before did not complete are due again. Events: [{dueAgain:@events}].").ConfigureAwait(false);
		}

		await foreach (var dueEvent in _dueEvents.Reader.ReadAllAsync(token).ConfigureAwait(false))
		{
			await _lock.WaitAsync(token).ConfigureAwait(false);

			try
			{
				// A dropped event is not kept any more: nobody completes it.
				if (!dueEvent.Token.IsCancellationRequested)
				{
					_handedOut.Add(dueEvent);
				}
			}
			finally
			{
				_lock.Release();
			}

			yield return dueEvent;
		}
	}

	/// <summary>The records of those events the machine of the session handed over that meet the condition.</summary>
	private int[] RecordsOf(SessionId sessionId, Func<DueEvent, bool> condition) =>
		_keptEvents.TryGetValue(sessionId, out var keptEvents) ? [.. from pair in keptEvents where condition(pair.Value.DueEvent) select pair.Key] : [];

	private void AppendScheduled(SessionId sessionId, PersistedScheduledEvent scheduledEvent)
	{
		var record = _log.Append((int)RecordType.Scheduled);
		record.AddId(SessionKey, sessionId);
		scheduledEvent.Store(record.Nested(EventKey));
	}

	private void AppendRemoved(int[] records)
	{
		foreach (var record in records)
		{
			_log.Append((int)RecordType.Removed).Add(RecordKey, record);
		}
	}

	private async ValueTask Init()
	{
		var restored = new Dictionary<int, KeptEvent>();

		foreach (var (number, type, record) in _log.Read())
		{
			switch ((RecordType)type)
			{
				case RecordType.Scheduled:
					restored[number] = new KeptEvent(GetSessionId(record, SessionKey), new PersistedScheduledEvent(record.Nested(EventKey)), _stop.Token);

					break;

				case RecordType.Removed:
					if (record.TryGet(RecordKey, out int removed) && restored.TryGetValue(removed, out var removedEvent))
					{
						restored.Remove(removed);
						removedEvent.Dispose();
					}

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		// Only the events that are kept now are written, in place of every record that was written.
		KeyValuePair<int, KeptEvent>[] keptEvents = [.. restored];

		await _log.Compact(
					  keptEvents.Length, () =>
										 {
											 restored.Clear();

											 foreach (var pair in keptEvents)
											 {
												 restored[_log.Count] = pair.Value;

												 AppendScheduled(pair.Value.DueEvent.SessionId, pair.Value.DueEvent.Event);
											 }
										 })
				  .ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Info))
		{
			var now = TimeProvider.GetUtcNow().UtcDateTime;
			var overdue = restored.Values.Count(keptEvent => keptEvent.DueEvent.Event.FireOn <= now);

			await Logger.Write(Level.Info, LoadedEventId, $@"Delayed events kept by the previous host are started again. Events: [{restored.Count:@events}], Overdue: [{overdue:@overdue}].")
						.ConfigureAwait(false);
		}

		foreach (var pair in restored)
		{
			Keep(pair.Key, pair.Value);
		}
	}

	/// <summary>An event that is dropped before its time, or whose host is suspended, does not become due.</summary>
	private async Task WaitUntilDue(DueEvent dueEvent)
	{
		var delay = dueEvent.Event.FireOn - TimeProvider.GetUtcNow().UtcDateTime;

		if (delay > TimeSpan.Zero)
		{
			try
			{
				await Task.Delay(delay, TimeProvider, dueEvent.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (dueEvent.Token.IsCancellationRequested)
			{
				return;
			}
			catch (Exception ex)
			{
				// As when the clock was set back so far that no timer waits that long: the other events are not hindered.
				if (Logger.IsEnabled(Level.Error))
				{
					await Logger.Write(
									Level.Error,
									WaitFailedEventId,
									$@"Error on waiting for the time of kept event. It is kept until the next start of a host. SessionId: [{dueEvent.SessionId:@sessionId}], SendId: [{dueEvent.Event.SendId:@sendId}], DueTime: [{dueEvent.Event.FireOn:@dueTime}].",
									ex)
								.ConfigureAwait(false);
				}

				return;
			}
		}

		_dueEvents.Writer.TryWrite(dueEvent);
	}

	/// <summary>The events are kept no longer, once that is written down. The caller holds the lock.</summary>
	private async ValueTask Remove(SessionId sessionId, int[] records)
	{
		if (records.Length == 0)
		{
			return;
		}

		AppendRemoved(records);

		await _log.Commit().ConfigureAwait(false);

		Drop(sessionId, records);
	}

	/// <summary>
	///     An event handed over after the scheduler stopped is in the storage only: it does not become due in this process,
	///     and the host that starts next loads it.
	/// </summary>
	private void Keep(int record, SessionId sessionId, PersistedScheduledEvent scheduledEvent)
	{
		if (_stop.IsCancellationRequested)
		{
			return;
		}

		Keep(record, new KeptEvent(sessionId, scheduledEvent, _stop.Token));
	}

	private void Keep(int record, KeptEvent keptEvent)
	{
		var sessionId = keptEvent.DueEvent.SessionId;

		_keptEvents.GetOrAdd(sessionId, static _ => [])[record] = keptEvent;

		WaitUntilDue(keptEvent.DueEvent).Forget(TaskMonitor);
	}

	/// <summary>The events in these records of the machine of the session are kept no longer. The caller holds the lock.</summary>
	private void Drop(SessionId sessionId, int[] records)
	{
		if (records.Length == 0)
		{
			return;
		}

		var keptEvents = _keptEvents[sessionId];

		foreach (var record in records)
		{
			var keptEvent = keptEvents[record];

			keptEvents.Remove(record);
			_handedOut.Remove(keptEvent.DueEvent);
			keptEvent.Dispose();
		}
	}

	private static SessionId GetSessionId(Bucket record, int key) => record.GetSessionId(key) ?? throw new PersistenceException(Resources.Exception_IncorrectDataFormat);

	/// <summary>A delayed event the scheduler keeps, with the source of its token.</summary>
	private sealed class KeptEvent : IDisposable
	{
		private readonly CancellationTokenSource _dropped;

		public KeptEvent(SessionId sessionId, PersistedScheduledEvent scheduledEvent, CancellationToken stopToken)
		{
			_dropped = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
			DueEvent = new DueEvent(sessionId, scheduledEvent, _dropped.Token);
		}

		/// <summary>
		///     What the host gets when the time has come. Its token is cancelled when the event is dropped or the scheduler
		///     stops.
		/// </summary>
		public DueEvent DueEvent { get; }

	#region Interface IDisposable

		public void Dispose()
		{
			_dropped.Cancel();
			_dropped.Dispose();
		}

	#endregion
	}

	private enum RecordType
	{
		Scheduled = 1,

		Removed = 2
	}
}
