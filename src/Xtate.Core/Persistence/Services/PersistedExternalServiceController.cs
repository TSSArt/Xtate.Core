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

using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedExternalServiceController : ExternalServiceController
{
	private const int NotResumableEventId = 15911;

	private const int SuspendedEventId = 15912;

	private const int ResultNotTakenEventId = 15913;

	public required ILogger<PersistedExternalServiceController> Logger { private get; [SetByIoC] init; }

	public required ISuspendSignal SuspendSignal { private get; [SetByIoC] init; }

	public required IResumeExternalService? ResumeExternalService { private get; [SetByIoC] init; }

	protected override async ValueTask<DataModelValue> GetResult()
	{
		if (ResumeExternalService is not null)
		{
			if (ExternalService is not IResumableExternalService resumableExternalService)
			{
				// The invoke ends with an error event, and the text of it does not say that the resume is the cause.
				if (Logger.IsEnabled(Level.Warning))
				{
					await Logger.Write(
									Level.Warning, NotResumableEventId,
									$@"The service of the invoke cannot be resumed: the invoke ends with an error. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], ServiceType: [{ExternalService.GetType().Name:@serviceType}].")
								.ConfigureAwait(false);
				}

				throw new InvalidOperationException(Resources.Exception_TheExternalServiceDoesNotSupportRestoringItsExecutionState);
			}

			await resumableExternalService.RestoreExecutionState().ConfigureAwait(false);
		}

		return await base.GetResult().ConfigureAwait(false);
	}

	/// <summary>
	///     A suspended state machine takes no event any more: the result is kept with the invoke, and is told after the
	///     resume.
	/// </summary>
	protected override async ValueTask SendResult(DataModelValue result)
	{
		try
		{
			await base.SendResult(result).ConfigureAwait(false);
		}
		catch (Exception ex) when (SuspendSignal.IsSuspendRequested)
		{
			if (Logger.IsEnabled(Level.Debug))
			{
				await Logger.Write(
								Level.Debug, ResultNotTakenEventId,
								$@"The suspended state machine does not take the result of the invoke, it gets the result after the resume. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}].",
								ex)
							.ConfigureAwait(false);
			}

			throw new ExternalServiceSuspendedException(Resources.Exception_ExternalServiceHasBeenSuspended, ex) { Owner = this, Result = result };
		}
	}

	protected override ValueTask HandleExecutionException(Exception exception)
	{
		if (exception is ExternalServiceSuspendedException suspendedException)
		{
			return ValueTask.FromException(suspendedException);
		}

		if (SuspendSignal.IsSuspendRequested)
		{
			return Suspend(exception);
		}

		return base.HandleExecutionException(exception);
	}

	/// <summary>
	///     The suspend cancelled the service, or it failed when the state machine takes no event any more and would never
	///     learn of it: the invoke is kept and runs again after the resume.
	/// </summary>
	private async ValueTask Suspend(Exception exception)
	{
		// The state machine does not learn of a service that failed at the suspend: the failure is told only here. An invoked
		// state machine that is not kept is destroyed by the suspend: that is no failure.
		var level = exception is OperationCanceledException or StateMachineDestroyedException { IsRequested: true } ? Level.Debug : Level.Warning;

		if (Logger.IsEnabled(level))
		{
			await Logger.Write(
							level, SuspendedEventId,
							$@"The invoke is suspended with its state machine. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], Exception: [{exception.GetType().Name:@exceptionType}].",
							exception)
						.ConfigureAwait(false);
		}

		throw new ExternalServiceSuspendedException(Resources.Exception_ExternalServiceHasBeenSuspended, exception) { Owner = this };
	}
}
