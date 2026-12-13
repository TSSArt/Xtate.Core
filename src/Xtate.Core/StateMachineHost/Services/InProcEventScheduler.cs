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
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

public class InProcEventScheduler : IEventScheduler, IDisposable, IAsyncDisposable
{
	private const int DispatchFailedEventId = 14201;

	private const int CancelEventEventId = 14202;

	private const int DiscardedEventId = 14203;

	private static readonly SendId EmptySendId = SendId.FromString(string.Empty);

	private readonly ExtCollection<SendId, ScheduledEvent> _scheduledEvents = [];

	public required TimeProvider TimeProvider { protected get; [SetByIoC] init; }

	public required IReadOnlyCollection<IEventRouter> EventRouters { private get; [SetByIoC] init; }

	public required ILogger<InProcEventScheduler> LoggerBase { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IEventScheduler

	public virtual ValueTask ScheduleEvent(IRouterEvent routerEvent, CancellationToken token)
	{
		if (routerEvent is not ScheduledEvent scheduledEvent)
		{
			scheduledEvent = new ScheduledEvent(routerEvent);
		}

		_scheduledEvents.Add(scheduledEvent.SendId ?? EmptySendId, scheduledEvent);

		DelayedFire(scheduledEvent).Forget(TaskMonitor);

		return ValueTask.CompletedTask;
	}

	public virtual async ValueTask CancelEvent(SendId sendId, CancellationToken token)
	{
		if (sendId == EmptySendId)
		{
			throw new ProcessorException(Resources.Exception_SendIdDoesNotSpecify);
		}

		if (_scheduledEvents.TryRemoveGroup(sendId, out var scheduledEventList))
		{
			// First the cancel, then its record: an event whose time comes while the log writes would be sent after its cancel.
			await CancelScheduledEvents(scheduledEventList, token).ConfigureAwait(false);

			await LogSafely.Write(() => LoggerBase.Write(Level.Debug, CancelEventEventId, $@"Delayed events are cancelled. SendId: [{sendId:@sendId}], Count: [{scheduledEventList.Count:@count}]")).ConfigureAwait(false);
		}
		else
		{
			// The event was sent already, or there never was one: the cancel has no effect.
			await LoggerBase.Write(Level.Debug, CancelEventEventId, $@"No delayed event to cancel. SendId: [{sendId:@sendId}], Count: [{0:@count}]").ConfigureAwait(false);
		}
	}

#endregion

	protected virtual ValueTask CancelScheduledEvents(IReadOnlyList<ScheduledEvent> scheduledEvents, CancellationToken token)
	{
		var task = scheduledEvents.Count == 1 ? scheduledEvents[0].CancelAsync() : Task.WhenAll(scheduledEvents.Select(static e => e.CancelAsync()));

		return new ValueTask(task);
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			List<Exception>? exceptions = null;

			while (_scheduledEvents.TryTake(out _, out var scheduledEvent))
			{
				try
				{
					scheduledEvent.Cancel();
				}
				catch (Exception ex)
				{
					exceptions ??= [];
					exceptions.Add(ex);
				}
			}

			if (exceptions != null)
			{
				throw new AggregateException(exceptions);
			}
		}
	}

	protected virtual async ValueTask DisposeAsyncCore()
	{
		// Each event is cancelled as soon as it is taken: one that is sent or cancelled by itself meanwhile disposes itself.
		var cancels = new List<Task>();

		while (_scheduledEvents.TryTake(out _, out var scheduledEvent))
		{
			cancels.Add(scheduledEvent.CancelAsync());
		}

		await Task.WhenAll(cancels).ConfigureAwait(false);

		if (cancels.Count > 0)
		{
			// The state machine ended before its events were sent.
			await LogSafely.Write(() => LoggerBase.Write(Level.Debug, DiscardedEventId, $@"Delayed events are discarded with their scheduler. Count: [{cancels.Count:@count}]")).ConfigureAwait(false);
		}
	}

	private IEventRouter GetEventRouter(FullUri? type)
	{
		foreach (var eventRouter in EventRouters)
		{
			if (eventRouter.CanHandle(type))
			{
				return eventRouter;
			}
		}

		throw new ProcessorException(Res.Format(Resources.Exception_InvalidType, type));
	}

	/// <summary>Sends the event, whose time has come, through the event router of its origin type.</summary>
	protected virtual async ValueTask DispatchEvent(ScheduledEvent scheduledEvent)
	{
		if (scheduledEvent.OriginType is not { } originType)
		{
			throw new PlatformException(Resources.Exception_OriginTypeMustBeProvidedInRouterEvent) { Owner = null! };
		}

		var eventRouter = GetEventRouter(originType);
		using var cts = CancellationTokenSource.CreateLinkedTokenSource(DisposeToken, scheduledEvent.CancellationToken);

		await eventRouter.Dispatch(scheduledEvent, cts.Token).ConfigureAwait(false);
	}

	protected virtual Task WaitForDispatch(ScheduledEvent scheduledEvent) => Task.Delay(TimeSpan.FromMilliseconds(scheduledEvent.DelayMs), TimeProvider, scheduledEvent.CancellationToken);

	private async Task DelayedFire(ScheduledEvent scheduledEvent)
	{
		try
		{
			await WaitForDispatch(scheduledEvent).ConfigureAwait(false);

			try
			{
				await DispatchEvent(scheduledEvent).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				// The machine gets no error event for a delayed event that was not sent: this record is the only trace. The dispatch
				// is cancelled when its event is cancelled or its machine ends: that is not a fault.
				await LoggerBase.Write(ex is OperationCanceledException ? Level.Debug : Level.Error,
								   DispatchFailedEventId,
								   $@"Error on dispatching event. EventName: [{scheduledEvent.Name:@eventName}], Target: [{scheduledEvent.Target?.ToLogString():@target}], ProcessorType: [{scheduledEvent.TargetType?.ToLogString():@processorType}], SenderServiceId: [{scheduledEvent.SenderServiceId:@senderServiceId}], DelayMs: [{scheduledEvent.DelayMs:@delayMs}], SendId: [{scheduledEvent.SendId:@sendId}]",
								   ex).ConfigureAwait(false);
			}
		}
		finally
		{
			_scheduledEvents.Remove(scheduledEvent.SendId ?? EmptySendId, scheduledEvent);

			scheduledEvent.Dispose();
		}
	}
}
