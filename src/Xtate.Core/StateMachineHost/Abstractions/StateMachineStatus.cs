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

namespace Xtate.StateMachineHost;

[InstantiatedByIoC]
public class StateMachineStatus : IStateMachineStatus, INotifyStateChanged
{
	private readonly TaskCompletionSource _acceptedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

#region Interface INotifyStateChanged

	public virtual ValueTask OnChanged(StateMachineInterpreterState state)
	{
		CurrentState = state;

		if (state == StateMachineInterpreterState.Accepted)
		{
			_acceptedTcs.TrySetResult();
		}

		return ValueTask.CompletedTask;
	}

#endregion

#region Interface IStateMachineStatus

	public Task WhenAccepted() => _acceptedTcs.Task;

	public void ForceCompleted()
	{
		_acceptedTcs.TrySetResult();
	}

	public void ForceFailed(Exception exception)
	{
		_acceptedTcs.TrySetException(exception);
	}

	public void ForceCancelled(CancellationToken token)
	{
		_acceptedTcs.TrySetCanceled(token);
	}

	public StateMachineInterpreterState CurrentState { get; private set; } = StateMachineInterpreterState.Initializing;

#endregion
}
