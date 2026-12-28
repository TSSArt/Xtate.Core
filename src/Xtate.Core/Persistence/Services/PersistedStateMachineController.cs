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

using Xtate.DataTypes;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedStateMachineController : StateMachineRuntimeController
{
	private const int InvokesNotEndedEventId = 15931;

	public required Deferred<IEventScheduler> EventScheduler { get; init; }

	public required PersistedExternalServiceScopeManager ExternalServiceScopeManager { private get; [SetByIoC] init; }

	public required ILogger<PersistedStateMachineController> Logger { private get; [SetByIoC] init; }

	protected override async ValueTask Start()
	{
		await base.Start().ConfigureAwait(false);

		_ = await EventScheduler().ConfigureAwait(false);
	}

	/// <summary>
	///     A suspended state machine ends its invokes and waits until this is written. The disposal of the scope is too late
	///     for it: the container disposes the storage of the invokes before their manager. After any other end nothing is
	///     written: the storage is removed, or, when a check point failed, it keeps the invokes of the check point before.
	/// </summary>
	protected override async ValueTask<DataModelValue> Run()
	{
		try
		{
			return await base.Run().ConfigureAwait(false);
		}
		catch (StateMachineSuspendedException)
		{
			await EndInvokes().ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>A suspend is not a failure: whoever waits for the result has got it.</summary>
	protected override async ValueTask<DataModelValue> ExecuteAsync()
	{
		try
		{
			return await base.ExecuteAsync().ConfigureAwait(false);
		}
		catch (StateMachineSuspendedException)
		{
			return DataModelValue.Undefined;
		}
	}

	/// <summary>A failure does not change how the state machine ended: it is suspended and stays kept.</summary>
	private async ValueTask EndInvokes()
	{
		try
		{
			await ExternalServiceScopeManager.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			await Logger.Write(Level.Error, InvokesNotEndedEventId, message: @"The invokes of the suspended state machine are not all disposed.", ex).ConfigureAwait(false);
		}
	}
}
