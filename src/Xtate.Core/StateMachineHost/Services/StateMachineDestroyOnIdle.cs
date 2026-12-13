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
using Xtate.Logging;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class StateMachineDestroyOnIdle
{
	private const int DestroySignalFailedEventId = 14301;

	private const int IdleDestroyEventId = 14302;

	private IStateMachineInterpreter? _stateMachineInterpreter;

	public required ILogger<StateMachineDestroyOnIdle> Logger { private get; [SetByIoC] init; }

	public required Func<ValueTask<IStateMachineInterpreter>> StateMachineInterpreterFactory { private get; [SetByIoC] init; }

	public required IDestroyOnIdleTimeout? DestroyOnIdleTimeout { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public ValueTask<INotifyStateChanged?> Factory()
	{
		var idlePeriod = DestroyOnIdleTimeout?.IdleTimeout;

		var stateTracker = idlePeriod != null && idlePeriod != Timeout.InfiniteTimeSpan ? new StateTracker(this) : null;

		return new ValueTask<INotifyStateChanged?>(stateTracker);
	}

	/// <summary>Writes a record from the thread of the timer, where a logger that throws at the call would end the process.</summary>
	private void Record(Func<ValueTask> write)
	{
		try
		{
			write().Forget(TaskMonitor);
		}
		catch (Exception)
		{
			// There is nobody left to tell. A write that fails later goes to the task monitor.
		}
	}

	private sealed class StateTracker(StateMachineDestroyOnIdle owner) : INotifyStateChanged, IDisposable, IAsyncDisposable
	{
		private readonly Timer _destroyTimer = new(DestroyOnIdle, owner, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

		public void Dispose() => _destroyTimer.Dispose();

#if NETCOREAPP3_0_OR_GREATER || NETSTANDARD2_1
		public ValueTask DisposeAsync() => _destroyTimer.DisposeAsync();
#else
		public ValueTask DisposeAsync()
		{
			_destroyTimer.Dispose();

			return ValueTask.CompletedTask;
		}
#endif

	#region Interface INotifyStateChanged

		public async ValueTask OnChanged(StateMachineInterpreterState state)
		{
			owner._stateMachineInterpreter ??= await owner.StateMachineInterpreterFactory().ConfigureAwait(false);

			if (state == StateMachineInterpreterState.Waiting)
			{
				_destroyTimer.Change(owner.DestroyOnIdleTimeout!.IdleTimeout, Timeout.InfiniteTimeSpan);
			}

			if (state == StateMachineInterpreterState.Proceed)
			{
				_destroyTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			}
		}

	#endregion

		private static void DestroyOnIdle(object? state)
		{
			var owner = (StateMachineDestroyOnIdle?)state;

			Infra.NotNull(owner);

			try
			{
				Infra.NotNull(owner._stateMachineInterpreter);

				owner._stateMachineInterpreter.TriggerDestroySignal();
			}
			catch (Exception ex)
			{
				owner.Record(() => owner.Logger.Write(Level.Error, DestroySignalFailedEventId, Resources.Message_AnErrorOccurredWhileTriggeringTheDestroySignal, ex));

				return;
			}

			// This destroy has no requester: the reason is that the state machine was idle for too long.
			owner.Record(() => owner.Logger.Write(Level.Info, IdleDestroyEventId, $@"State machine is destroyed because it was idle. IdleTimeout: [{owner.DestroyOnIdleTimeout?.IdleTimeout:@idleTimeout}]"));
		}
	}
}
