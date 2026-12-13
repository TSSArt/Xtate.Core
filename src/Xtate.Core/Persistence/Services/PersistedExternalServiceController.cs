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
using Xtate.Logging;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedExternalServiceController : ExternalServiceController
{
	private const int NotResumableEventId = 15911;

	private const int SuspendedEventId = 15912;

	public required ILogger<PersistedExternalServiceController> Logger { private get; [SetByIoC] init; }

	public required ISuspendSignal SuspendSignal { private get; [SetByIoC] init; }

	public required IExternalService ResumableExternalService { private get; [SetByIoC] init; }

	public required IResumeExternalService? ResumeExternalService { private get; [SetByIoC] init; }

	protected override async ValueTask<DataModelValue> GetResult()
	{
		if (ResumeExternalService is not null)
		{
			if (ResumableExternalService is not IResumableExternalService resumableExternalService)
			{
				// The invoke ends with an error event, and the text of it does not say that the resume is the cause.
				if (Logger.IsEnabled(Level.Warning))
				{
					var serviceType = ResumableExternalService.GetType().Name;

					await Logger.Write(
									Level.Warning, NotResumableEventId,
									$@"The service of the invoke cannot be resumed: the invoke ends with an error. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], ServiceType: [{serviceType:@serviceType}].")
								.ConfigureAwait(false);
				}

				throw new InvalidOperationException(Resources.Exception_TheExternalServiceDoesNotSupportRestoringItsExecutionState);
			}

			await resumableExternalService.RestoreExecutionState().ConfigureAwait(false);
		}

		return await base.GetResult().ConfigureAwait(false);
	}

	protected override ValueTask HandleExecutionException(Exception exception)
	{
		if (exception is ExternalServiceSuspendedException suspendedException)
		{
			return ValueTask.FromException(suspendedException);
		}

		if (exception is OperationCanceledException && SuspendSignal.IsSuspendRequested)
		{
			return Suspend(exception);
		}

		return base.HandleExecutionException(exception);
	}

	/// <summary>The cancellation of the invoke is a suspend: the invoke is kept and runs again after the resume.</summary>
	private async ValueTask Suspend(Exception cancellation)
	{
		if (Logger.IsEnabled(Level.Debug))
		{
			await Logger.Write(Level.Debug, SuspendedEventId, $@"The invoke is cancelled by the suspend and is suspended. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}].")
						.ConfigureAwait(false);
		}

		throw new ExternalServiceSuspendedException(Resources.Exception_ExternalServiceHasBeenSuspended, cancellation) { Owner = this };
	}
}
