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

using System.Diagnostics;
using Xtate.Logging;

namespace Xtate.IoBoundTask.Services;

public class IoBoundTaskScheduler : TaskScheduler
{
	private const int SchedulerFailedEventId = 10101;

	private const int WorkerStartFailedEventId = 10102;

	private const int WorkerStartFailureReportSeconds = 10;

	private const int NoWaitTimeout = 0;

	private const int IndefiniteTimeout = -1;

	private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

	private static readonly ConcurrentQueue<IoBoundTaskScheduler> SchedulerQueue = new();

	private static readonly Semaphore WaitingSemaphore = new(initialCount: 0, int.MaxValue);

	[ThreadStatic]
	private static IoBoundTaskScheduler? _executingScheduler;

	private static long _lastWorkerStartFailureReport;

	private readonly ConcurrentQueue<Task> _taskQueue = new();

	private readonly ILogger<IoBoundTaskScheduler>? _logger;

	private int _availableWorkerSlots;

	static IoBoundTaskScheduler() => ThreadPool.RegisterWaitForSingleObject(WaitingSemaphore, StartNewWorker, state: null, IndefiniteTimeout, executeOnlyOnce: false);

	/// <param name="maximumConcurrencyLevel">How many workers run the queued tasks of this scheduler at once.</param>
	/// <param name="logger">
	///     Where the failures of the scheduler go. The scheduler is not made by the container, and its workers are threads of
	///     nobody, so the one who makes it gives the logger. Without one only <see cref="Trace" /> gets the failures.
	/// </param>
	public IoBoundTaskScheduler(int maximumConcurrencyLevel = 256, ILogger<IoBoundTaskScheduler>? logger = null)
	{
		Infra.RequiresPositive(maximumConcurrencyLevel);

		MaximumConcurrencyLevel = _availableWorkerSlots = maximumConcurrencyLevel;
		_logger = logger;
	}

	public static TimeSpan KeepAliveThreadTimeout
	{
		get;
		private set
		{
			if (value < TimeSpan.Zero || value > TimeSpan.FromSeconds(60))
			{
				throw new ArgumentOutOfRangeException(nameof(KeepAliveThreadTimeout), Resources.Exception_ValueMustBeBetween0and60Seconds);
			}

			field = value;
		}
	} = TimeSpan.FromSeconds(5);

	public override int MaximumConcurrencyLevel { get; }

	private static void StartNewWorker(object? _0, bool _1)
	{
		try
		{
			new Thread(WorkerThread) { IsBackground = true }.Start();
		}
		catch (Exception ex)
		{
			// The attempt is repeated at once, so a worker that cannot start would write one record after another: at most one in a while.
			if (SchedulerQueue.TryPeek(out var scheduler) && scheduler._logger is { } logger && ShouldReportWorkerStartFailure())
			{
				Wait(() => logger.Write(Level.Error, WorkerStartFailedEventId, $@"IoBoundTaskScheduler cannot start a worker thread, blocking work waits. Waiting: [{scheduler._taskQueue.Count:@queueLength}]", ex));
			}

			WaitingSemaphore.Release();
		}
	}

	private static bool ShouldReportWorkerStartFailure()
	{
		var now = Stopwatch.GetTimestamp();
		var last = Interlocked.Read(ref _lastWorkerStartFailureReport);

		if (last != 0 && now - last < Stopwatch.Frequency * WorkerStartFailureReportSeconds)
		{
			return false;
		}

		return Interlocked.CompareExchange(ref _lastWorkerStartFailureReport, now, last) == last;
	}

	private static void WorkerThread()
	{
		var signaled = true;

		while (signaled)
		{
			if (SchedulerQueue.TryDequeue(out var scheduler))
			{
				scheduler.WorkerRunQueuedTasks();
			}

			signaled = WaitingSemaphore.WaitOne(NoWaitTimeout);

			if (!signaled && KeepAliveThreadTimeout > TimeSpan.Zero)
			{
				signaled = WaitingSemaphore.WaitOne(KeepAliveThreadTimeout);
			}
		}
	}

	private void PublishSchedulerException(Exception ex)
	{
		Trace.TraceError(Resources.Exception_IoBoundTaskSchedulerInfrastructureFailure, ex);

		// The failure is rethrown on a thread of nobody, which ends the process: this is the last place to write it.
		if (_logger is { } logger)
		{
			Wait(() => logger.Write(Level.Error, SchedulerFailedEventId, $@"IoBoundTaskScheduler infrastructure failure. MaximumConcurrencyLevel: [{MaximumConcurrencyLevel:@maximumConcurrencyLevel}]", ex));
		}
	}

	/// <summary>
	///     Waits for a record written from a thread that has nobody to await it: the process may end right after. A failing
	///     log writer must neither hide the failure of the scheduler nor stop a worker.
	/// </summary>
	private static void Wait(Func<ValueTask> write)
	{
		try
		{
			var task = write();

			if (!task.IsCompleted)
			{
				task.AsTask().Wait(WriteTimeout);
			}
		}
		catch
		{
			// Nothing else can be done from here.
		}
	}

	private void WorkerRunQueuedTasks()
	{
		try
		{
			ProcessTaskQueue();

			while (!_taskQueue.IsEmpty)
			{
				if (TryAcquireWorkerSlot())
				{
					ProcessTaskQueue();
				}
				else
				{
					break;
				}
			}
		}
		catch (Exception ex)
		{
			PublishSchedulerException(ex);

			throw;
		}
	}

	private void ProcessTaskQueue()
	{
		var previousScheduler = _executingScheduler;
		_executingScheduler = this;

		try
		{
			while (_taskQueue.TryDequeue(out var task))
			{
				TryExecuteTask(task);
			}
		}
		finally
		{
			_executingScheduler = previousScheduler;
			Interlocked.Increment(ref _availableWorkerSlots);
		}
	}

	protected override void QueueTask(Task task)
	{
		_taskQueue.Enqueue(task);

		if (TryAcquireWorkerSlot())
		{
			SchedulerQueue.Enqueue(this);

			WaitingSemaphore.Release();
		}
	}

	private bool TryAcquireWorkerSlot()
	{
		var initVal = _availableWorkerSlots;

		while (initVal > 0)
		{
			if (Interlocked.CompareExchange(ref _availableWorkerSlots, initVal - 1, initVal) is var oldVal && oldVal == initVal)
			{
				return true;
			}

			initVal = oldVal;
		}

		return false;
	}

	protected override IEnumerable<Task> GetScheduledTasks() => _taskQueue;

	protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => ReferenceEquals(_executingScheduler, this) && TryExecuteTask(task);
}
