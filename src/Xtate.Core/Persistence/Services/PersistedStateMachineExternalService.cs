// Copyright © 2019-2027 Sergii Artemenko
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
using Xtate.DataTypes;
using Xtate.Logging;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedStateMachineExternalService : StateMachineExternalService, IResumableExternalService
{
	private const int DestroyIgnoredEventId = 15921;

	private StateMachineClass? _stateMachineClass;

	public required ISuspendSignal SuspendSignal { private get; [SetByIoC] init; }

	/// <summary>The options of the machine that invokes: the invoked machine is persisted as it is.</summary>
	public required IPersistenceOptions ParentPersistenceOptions { private get; [SetByIoC] init; }

	public required ILogger<PersistedStateMachineExternalService> Logger { private get; [SetByIoC] init; }

	/// <summary>Whether the invoked machine is being suspended: one that is not kept is destroyed instead.</summary>
	private bool IsBeingSuspended => SuspendSignal.IsSuspendRequested && ParentPersistenceOptions.PersistenceLevel != PersistenceLevel.None;

#region Interface IResumableExternalService

	public ValueTask RestoreExecutionState()
	{
		_stateMachineClass = new ResumedInvokedStateMachine(SessionId, ParentSessionId, RootSessionId, InvokeId, Type) { RuntimeData = ParentStateMachineRuntimeData };

		return ValueTask.CompletedTask;
	}

#endregion

	/// <summary>An invoked machine that suspends itself after its parent did is no failure either.</summary>
	protected override async ValueTask<DataModelValue> Execute()
	{
		try
		{
			return await base.Execute().ConfigureAwait(false);
		}
		catch (StateMachineSuspendedException ex) when (DestroyToken.IsCancellationRequested)
		{
			throw new OperationCanceledException(ex.Message, ex, DestroyToken);
		}
	}

	protected override StateMachineClass GetInvokedStateMachineClass()
	{
		var stateMachineClass = _stateMachineClass ?? base.GetInvokedStateMachineClass();

		// Of the options of the parent only this one: the others, such as XInclude, are for its own document alone.
		stateMachineClass.Configure<StateMachineOptions.StateMachineOptions>(options => options.PersistenceLevel = ParentPersistenceOptions.PersistenceLevel);

		return stateMachineClass;
	}

	// When the host is suspended, the invoked state machine suspends itself, as every other one does. The parent may suspend
	// first and cancel or dispose its invoke while the invoked one still runs a macrostep: destroying it then would end it
	// with an error and remove its persisted state, so it could not be resumed with its parent.
	protected override void Dispose(bool disposing)
	{
		if (!IsBeingSuspended)
		{
			base.Dispose(disposing);
		}
	}

	public override async ValueTask Destroy(Exception? reason = null)
	{
		if (!IsBeingSuspended)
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

	protected override ValueTask DisposeAsyncCore() => IsBeingSuspended ? default : base.DisposeAsyncCore();
}
