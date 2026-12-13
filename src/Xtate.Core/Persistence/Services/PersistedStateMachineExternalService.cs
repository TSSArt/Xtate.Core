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

using Xtate.Class;
using Xtate.Logging;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedStateMachineExternalService : StateMachineExternalService, IResumableExternalService
{
	private const int DestroyIgnoredEventId = 15921;

	private StateMachineClass? _stateMachineClass;

	public required ISuspendSignal SuspendSignal { private get; [SetByIoC] init; }

	public required ILogger<PersistedStateMachineExternalService> Logger { private get; [SetByIoC] init; }

#region Interface IResumableExternalService

	public ValueTask RestoreExecutionState()
	{
		_stateMachineClass = new ResumedInvokedStateMachine(SessionId, ParentSessionId, InvokeId, Type) { RuntimeData = ParentStateMachineRuntimeData };

		return ValueTask.CompletedTask;
	}

#endregion

	protected override StateMachineClass GetInvokedStateMachineClass() => _stateMachineClass ?? base.GetInvokedStateMachineClass();

	// When the host is suspended, the invoked state machine suspends itself, as every other one does. The parent may suspend
	// first and cancel or dispose its invoke while the invoked one still runs a macrostep: destroying it then would end it
	// with an error and remove its persisted state, so it could not be resumed with its parent.
	protected override void Dispose(bool disposing)
	{
		if (!SuspendSignal.IsSuspendRequested)
		{
			base.Dispose(disposing);
		}
	}

	public override async ValueTask Destroy(Exception? reason = null)
	{
		if (!SuspendSignal.IsSuspendRequested)
		{
			await base.Destroy(reason).ConfigureAwait(false);

			return;
		}

		// The machine lives on and is resumed with its parent.
		if (Logger.IsEnabled(Level.Info))
		{
			var reasonType = reason?.GetType().Name;

			await Logger.Write(
							Level.Info, DestroyIgnoredEventId,
							$@"Destroy of the invoked state machine is ignored while a suspend is under way. SessionId: [{SessionId:@sessionId}], InvokeId: [{InvokeId:@invokeId}], Reason: [{reasonType:@reason}].")
						.ConfigureAwait(false);
		}
	}

	protected override ValueTask DisposeAsyncCore() => SuspendSignal.IsSuspendRequested ? default : base.DisposeAsyncCore();
}
