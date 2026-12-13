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
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

/// <summary>
///     The scheduler of a host that shares its state machines with no other host: the host is its own
///     <see cref="ISuspendedEventScheduler" />. It keeps the delayed events the state machines handed over in the storage
///     of the host, so they outlive the process.
///     <para>
///         When the time of a kept event has come, the tree of the state machine that sent it is resumed and the event is
///         sent through that machine, as it would have been without the hand-over. The root of the tree is asked from
///         <see cref="IStateMachineDirectory" /> then: when it knows no such machine, the machine ended and the event is
///         dropped. While the machine is not in memory yet, the scheduler tries again after a second. The event leaves
///         the storage of the scheduler only when the machine has it: after a failure of the process in between it is
///         sent twice, never lost. An event that could not be given to its machine for another reason stays kept, and the
///         host that starts next sends it.
///     </para>
/// </summary>
[InstantiatedByIoC]
public class LocalSuspendedEventScheduler : ISuspendedEventScheduler, IAsyncInitialization, IDisposable
{
	private const int SendFailedEventId = 15101;

	private const int RemoveFailedEventId = 15102;

	private const int SessionKey = 1;

	private const int EventKey = 2;

	private const int RecordKey = 3;

	private const int MachineUnknownEventId = 15103;

	private const int RefusedEventId = 15104;

	private const int SentNotRemovedEventId = 15105;

	private const int LoadedEventId = 15106;

	/// <summary>
	///     An event that is refused again and again is said at each try at Debug, and at Warning at this attempt and then
	///     once in this many.
	/// </summary>
	private const int RefusedWarningEveryAttempts = 60;

	private const int RefusedWarningFirstAttempt = 10;

	/// <summary>How long the scheduler waits before it tries again to send an event whose state machine is not in memory yet.</summary>
	private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

	/// <summary>Ended before <see cref="_stop" /> is disposed: the host signal does not cancel it after that.</summary>
	private readonly SuspendRegistration _hostSuspended;

	private readonly AsyncInit<LocalSuspendedEventScheduler> _init = new(scheduler => scheduler.Init());

	/// <summary>The delayed events that were handed over and are not sent yet, by the record they are kept in.</summary>
	private readonly Dictionary<int, KeptEvent> _keptEvents = [];

	/// <summary>Held by every call and by the send of a kept event: the records are written in the order of the calls.</summary>
	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	/// <summary>Cancelled when the host is suspended or gone: no kept event is sent any more, all stay in the storage.</summary>
	private readonly CancellationTokenSource _stop = new();

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	/// <summary>The suspend signal of the host: a host that is suspended sends no kept event.</summary>
	public required IHostSuspendSignal HostSuspendSignal
	{
		[SetByIoC] init => _hostSuspended = value.Register(_stop.Cancel);
	}

	public required IStateMachineDirectory StateMachineDirectory { private get; [SetByIoC] init; }

	public required Deferred<IOnDemandStateMachineScopeManager> ScopeManager { private get; [SetByIoC] init; }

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

	public async ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents)
	{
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
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var records = RecordsOf(sessionId, sendId);

			if (records.Length == 0)
			{
				return;
			}

			AppendRemoved(records);

			await _log.Commit().ConfigureAwait(false);

			Drop(records);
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
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var records = RecordsOf(sessionId, sendId: null);

			if (records.Length == 0)
			{
				return;
			}

			Drop(records);
			AppendRemoved(records);

			try
			{
				await _log.Commit().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				if (Logger.IsEnabled(Level.Warning))
				{
					await Logger.Write(Level.Warning, RemoveFailedEventId, $@"Error on removing kept events of ended state machine. SessionId: [{sessionId:@sessionId}].", ex).ConfigureAwait(false);
				}
			}
		}
		finally
		{
			_lock.Release();
		}
	}

#endregion

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			_hostSuspended.Dispose();
			_stop.Cancel();
			_stop.Dispose();
		}
	}

	/// <summary>The records of the events the machine of the session handed over, all of them or those of the send.</summary>
	private int[] RecordsOf(SessionId sessionId, SendId? sendId) =>
		[.. from pair in _keptEvents where pair.Value.SessionId == sessionId && (sendId is null || pair.Value.Event.SendId == sendId) select pair.Key];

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
		foreach (var (number, type, record) in _log.Read())
		{
			switch ((RecordType)type)
			{
				case RecordType.Scheduled:
					_keptEvents[number] = new KeptEvent(GetSessionId(record, SessionKey), new PersistedScheduledEvent(record.Nested(EventKey)), _stop.Token);

					break;

				case RecordType.Removed:
					if (record.TryGet(RecordKey, out int removed))
					{
						Drop(removed);
					}

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		// Only the events that are kept now are written, in place of every record that was written.
		KeyValuePair<int, KeptEvent>[] keptEvents = [.. _keptEvents];

		await _log.Compact(
					  keptEvents.Length, () =>
										 {
											 _keptEvents.Clear();

											 foreach (var pair in keptEvents)
											 {
												 _keptEvents[_log.Count] = pair.Value;

												 AppendScheduled(pair.Value.SessionId, pair.Value.Event);
											 }
										 })
				  .ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Info))
		{
			var now = TimeProvider.GetUtcNow().UtcDateTime;
			var overdue = _keptEvents.Values.Count(keptEvent => keptEvent.Event.FireOn <= now);

			await Logger.Write(Level.Info, LoadedEventId, $@"Delayed events kept by the previous host are started again. Events: [{_keptEvents.Count:@events}], Overdue: [{overdue:@overdue}].")
						.ConfigureAwait(false);
		}

		foreach (var pair in _keptEvents)
		{
			SendInTime(pair.Key, pair.Value).Forget(TaskMonitor);
		}
	}

	/// <summary>
	///     Waits for the time of the kept event and gives it to the state machine that sent it, which sends it. An event
	///     of a machine the directory does not know is not sent: the machine ended.
	/// </summary>
	private async Task SendInTime(int record, KeptEvent keptEvent)
	{
		var token = keptEvent.Token;

		try
		{
			var delay = keptEvent.Event.FireOn - TimeProvider.GetUtcNow().UtcDateTime;

			if (delay > TimeSpan.Zero)
			{
				await Task.Delay(delay, TimeProvider, token).ConfigureAwait(false);
			}

			var scopeManager = await ScopeManager().ConfigureAwait(false);
			var attempts = 0;

			while (true)
			{
				token.ThrowIfCancellationRequested();

				if (await StateMachineDirectory.FindRoot(keptEvent.SessionId).ConfigureAwait(false) is not { } rootSessionId)
				{
					// The event is dropped as if it had been sent.
					if (Logger.IsEnabled(Level.Warning))
					{
						await Logger.Write(
										Level.Warning,
										MachineUnknownEventId,
										$@"Kept event is dropped: the directory does not know its state machine. SessionId: [{keptEvent.SessionId:@sessionId}], SendId: [{keptEvent.Event.SendId:@sendId}], EventName: [{keptEvent.Event.Name:@eventName}], DueTime: [{keptEvent.Event.FireOn:@dueTime}].")
									.ConfigureAwait(false);
					}

					break;
				}

				try
				{
					await scopeManager.ReturnDueEvent(rootSessionId, keptEvent.SessionId, keptEvent.Event, token).ConfigureAwait(false);

					break;
				}
				catch (EventRefusedException ex)
				{
					attempts++;

					var level = attempts == RefusedWarningFirstAttempt || (attempts > RefusedWarningFirstAttempt && attempts % RefusedWarningEveryAttempts == 0) ? Level.Warning : Level.Debug;

					if (Logger.IsEnabled(level))
					{
						await Logger.Write(
										level,
										RefusedEventId,
										$@"Kept event is refused by its state machine. It is tried again. SessionId: [{keptEvent.SessionId:@sessionId}], SendId: [{keptEvent.Event.SendId:@sendId}], Attempts: [{attempts:@attempts}], Reason: [{ex.Message:@reason}].")
									.ConfigureAwait(false);
					}

					await Task.Delay(RetryDelay, TimeProvider, token).ConfigureAwait(false);
				}
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
			// The event was cancelled, its state machine ended, or the host is suspended and keeps the event.
			return;
		}
		catch (Exception ex)
		{
			// The state machine does not have the event: the scheduler keeps it, and the host that starts next sends it.
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(
								Level.Error,
								SendFailedEventId,
								$@"Error on sending kept event. It is kept until the next start of a host. SessionId: [{keptEvent.SessionId:@sessionId}], SendId: [{keptEvent.Event.SendId:@sendId}], EventName: [{keptEvent.Event.Name:@eventName}], DueTime: [{keptEvent.Event.FireOn:@dueTime}].",
								ex)
							.ConfigureAwait(false);
			}

			return;
		}

		try
		{
			await Remove(record, keptEvent).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// The event is with its machine, but its removal is not written: it is sent again after the next start.
			if (Logger.IsEnabled(Level.Warning))
			{
				await Logger.Write(
								Level.Warning,
								SentNotRemovedEventId,
								$@"Kept event is sent but its removal is not written: it may be sent a second time after the next start. SessionId: [{keptEvent.SessionId:@sessionId}], SendId: [{keptEvent.Event.SendId:@sendId}].",
								ex)
							.ConfigureAwait(false);
			}
		}
	}

	/// <summary>The kept event is with its state machine, or the machine ended: the scheduler keeps it no longer.</summary>
	private async ValueTask Remove(int record, KeptEvent keptEvent)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			// The event was dropped meanwhile: it was cancelled, or its state machine ended.
			if (!_keptEvents.TryGetValue(record, out var current) || current != keptEvent)
			{
				return;
			}

			AppendRemoved([record]);

			await _log.Commit().ConfigureAwait(false);

			Drop(record);
		}
		finally
		{
			_lock.Release();
		}
	}

	private void Keep(int record, SessionId sessionId, PersistedScheduledEvent scheduledEvent)
	{
		var keptEvent = new KeptEvent(sessionId, scheduledEvent, _stop.Token);

		_keptEvents[record] = keptEvent;

		SendInTime(record, keptEvent).Forget(TaskMonitor);
	}

	private void Drop(int[] records)
	{
		foreach (var record in records)
		{
			Drop(record);
		}
	}

	private void Drop(int record)
	{
		if (_keptEvents.TryGetValue(record, out var keptEvent))
		{
			_keptEvents.Remove(record);
			keptEvent.Dispose();
		}
	}

	private static SessionId GetSessionId(Bucket record, int key) => record.GetSessionId(key) ?? throw new PersistenceException(Resources.Exception_IncorrectDataFormat);

	/// <summary>A delayed event the scheduler keeps for the state machine of the session, with the end of its wait.</summary>
	private sealed class KeptEvent : IDisposable
	{
		private readonly CancellationTokenSource _dropped;

		public KeptEvent(SessionId sessionId, PersistedScheduledEvent scheduledEvent, CancellationToken stopToken)
		{
			SessionId = sessionId;
			Event = scheduledEvent;
			_dropped = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
			Token = _dropped.Token;
		}

		public SessionId SessionId { get; }

		public PersistedScheduledEvent Event { get; }

		/// <summary>Cancelled when the event is dropped or the scheduler stops.</summary>
		public CancellationToken Token { get; }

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
