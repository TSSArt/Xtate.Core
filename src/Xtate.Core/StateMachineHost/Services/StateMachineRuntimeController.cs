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

using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class StateMachineRuntimeController : IStateMachineController, IAsyncInitialization
{
	private readonly TaskCompletionSource<DataModelValue> _completedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly AsyncInit<StateMachineRuntimeController> _start = new(smc => smc.Start());

	public required IStateMachineStatus StateMachineStatus { private get; [SetByIoC] init; }

	public required IStateMachineInterpreter StateMachineInterpreter { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required IEventDispatcher EventDispatcher { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public virtual ValueTask InitializeAsync() => AsyncInit.For(this).Run(_start);

#endregion

#region Interface IEventDispatcher

	public virtual ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token) => EventDispatcher.Dispatch(incomingEvent, token);

#endregion

#region Interface IExternalService

	public virtual ValueTask<DataModelValue> GetResult() => new(_completedTcs.Task);

	public virtual async ValueTask Destroy(Exception? reason = null)
	{
		StateMachineInterpreter.TriggerDestroySignal(reason);

		try
		{
			await _completedTcs.Task.ConfigureAwait(false);
		}
		catch (StateMachineDestroyedException) { }
	}

#endregion

	protected virtual async ValueTask Start()
	{
		ExecuteAsync().Forget(TaskMonitor);

		await StateMachineStatus.WhenAccepted().ConfigureAwait(false);
	}

	/// <summary>Runs the state machine to its end. Its scope is disposed only after this returned.</summary>
	protected virtual ValueTask<DataModelValue> Run() => StateMachineInterpreter.Run();

	private async ValueTask<DataModelValue> ExecuteAsync()
	{
		try
		{
			var result = await Run().ConfigureAwait(false);

			StateMachineStatus.ForceCompleted();

			_completedTcs.TrySetResult(result);

			return result;
		}
		catch (OperationCanceledException ex)
		{
			StateMachineStatus.ForceCancelled(ex.CancellationToken);

			_completedTcs.TrySetCanceled(ex.CancellationToken);

			throw;
		}
		catch (Exception ex)
		{
			StateMachineStatus.ForceFailed(ex);

			_completedTcs.TrySetException(ex);

			// A requested destroy and a suspend are ordinary ends, not failures: whoever waits gets them through the result, and
			// StateMachineScopeManager records how the state machine ended. Anything else goes to the task monitor, which logs it.
			if (IsOrdinaryEnd(ex))
			{
				return DataModelValue.Undefined;
			}

			throw;
		}
	}

	/// <summary>
	///     The end that was asked for: a destroy by request, whatever its reason is, or a suspend. A destroy that the state
	///     machine
	///     caused itself (an unhandled error, a livelock, a closed queue) is a failure.
	/// </summary>
	private static bool IsOrdinaryEnd(Exception exception) => exception is StateMachineSuspendedException or StateMachineDestroyedException { IsRequested: true };
}
