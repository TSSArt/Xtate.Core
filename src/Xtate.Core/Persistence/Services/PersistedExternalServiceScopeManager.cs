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
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Scxml;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

[InstantiatedByIoC]
public class PersistedExternalServiceScopeManager : ExternalServiceScopeManager, IAsyncInitialization
{
	private const int InvokeKey = 3;

	private const int RefIdKey = 4;

	/// <summary>The state of an invoke (<see cref="IExternalServiceState" />).</summary>
	private const int StateKey = 6;

	private const int ResumeFailedEventId = 15901;

	private const int InvokeNotRemovedEventId = 15902;

	private const int ResumingEventId = 15903;

	private const int ResumeErrorNotDeliveredEventId = 15904;

	private readonly AsyncInit<PersistedExternalServiceScopeManager> _init = new(manager => manager.Init());

	/// <summary>The invokes whose record is kept, by their id: an invoke the machine cancels is not kept any more.</summary>
	private readonly ConcurrentDictionary<InvokeId, PersistedInvokeData> _invokes = new();

	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	public required Func<InvokeData, ValueTask<ResumeExternalServiceClass>> ResumeExternalServiceClassFactory { private get; [SetByIoC] init; }

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

	public required IEventDispatcher EventDispatcher { private get; [SetByIoC] init; }

	public required DataConverter DataConverter { private get; [SetByIoC] init; }

	public required ILogger<PersistedExternalServiceScopeManager> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_init);

#endregion

	private async ValueTask Init()
	{
		var invokes = new Dictionary<int, PersistedInvokeData>();

		foreach (var (number, type, record) in _log.Read())
		{
			switch ((RecordType)type)
			{
				case RecordType.Added:
					invokes.Add(number, new PersistedInvokeData(record.Nested(InvokeKey)) { RefId = number, State = record.GetDataModelValue(StateKey) });

					break;

				case RecordType.StateSet:
					if (invokes.TryGetValue(record.GetInt32(RefIdKey), out var changed))
					{
						changed.State = record.GetDataModelValue(StateKey);
					}

					break;

				case RecordType.Removed:
					invokes.Remove(record.GetInt32(RefIdKey));

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		await _log.Compact(
					  invokes.Count, () =>
									 {
										 foreach (var invokeData in invokes.Values)
										 {
											 AppendAdded(invokeData);
										 }
									 })
				  .ConfigureAwait(false);

		if (invokes.Count > 0)
		{
			var index = 0;
			var resumeTasks = new Task[invokes.Count];

			foreach (var invokeData in invokes.Values)
			{
				resumeTasks[index++] = Resume(invokeData);
			}

			await Task.WhenAll(resumeTasks).ConfigureAwait(false);
		}
	}

	private async Task Resume(PersistedInvokeData invokeData)
	{
		if (Logger.IsEnabled(Level.Debug))
		{
			await Logger.Write(
							Level.Debug, ResumingEventId,
							$@"Invoke of the resumed state machine is started again. InvokeId: [{invokeData.InvokeId:@invokeId}], Type: [{invokeData.Type.ToLogString():@type}].")
						.ConfigureAwait(false);
		}

		ExternalServiceClass externalServiceClass;

		try
		{
			externalServiceClass = await ResumeExternalServiceClassFactory(invokeData).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			try
			{
				await RemoveInvokeLogged(invokeData).ConfigureAwait(false);
			}
			catch
			{
				// Told by RemoveInvokeLogged: the invoke is tried again after the next start.
			}

			await ResumeFailed(invokeData, ex).ConfigureAwait(false);

			return;
		}

		try
		{
			await StartInternal(invokeData, externalServiceClass, DisposeToken).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			await ResumeFailed(invokeData, ex).ConfigureAwait(false);
		}
	}

	/// <summary>
	///     For the machine its invoke was running: it gets the failure as the error of the invoke, as when the service fails
	///     while it runs. One invoke that fails does not fail the resume of the others.
	/// </summary>
	private async ValueTask ResumeFailed(PersistedInvokeData invokeData, Exception exception)
	{
		if (Logger.IsEnabled(Level.Error))
		{
			await Logger.Write(
							Level.Error, ResumeFailedEventId,
							$@"Error on starting invoke of the resumed state machine. InvokeId: [{invokeData.InvokeId:@invokeId}], Type: [{invokeData.Type.ToLogString():@type}].", exception)
						.ConfigureAwait(false);
		}

		var errorEvent = new IncomingEvent
						 {
							 Type = EventType.External,
							 Name = EventName.GetErrorInvokeName(invokeData.InvokeId),
							 InvokeId = invokeData.InvokeId,
							 OriginType = Const.ScxmlIoProcessorId,
							 Data = DataConverter.FromException(exception)
						 };

		try
		{
			await EventDispatcher.Dispatch(errorEvent, DisposeToken).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			await Logger.Write(
							Level.Error, ResumeErrorNotDeliveredEventId,
							$@"The failure of the resumed invoke is not delivered to its state machine. InvokeId: [{invokeData.InvokeId:@invokeId}].", ex)
						.ConfigureAwait(false);
		}
	}

	/// <summary>
	///     The machine does not want the invoke any more: its record is removed before the service is told, so a host that
	///     starts while the service is still ending does not start it again.
	/// </summary>
	public override async ValueTask Cancel(InvokeId invokeId, Exception? reason, CancellationToken token)
	{
		if (_invokes.TryGetValue(invokeId, out var invokeData))
		{
			await RemoveInvokeLogged(invokeData).ConfigureAwait(false);
		}

		await base.Cancel(invokeId, reason, token).ConfigureAwait(false);
	}

	/// <summary>
	///     A start that fails is thrown to the machine, which raises an error event, as without persistence. A suspend is
	///     not a failure: the invoke stays kept, and its result tells it.
	/// </summary>
	public override async ValueTask<ExternalServiceResult> Start(ExternalServiceClass externalServiceClass, CancellationToken token)
	{
		var invokeData = CreatePersistedInvokeData(externalServiceClass);

		await AddInvoke(invokeData, token).ConfigureAwait(false);

		return await StartInternal(invokeData, externalServiceClass, token).ConfigureAwait(false);
	}

	private async ValueTask<ExternalServiceResult> StartInternal(PersistedInvokeData invokeData, ExternalServiceClass externalServiceClass, CancellationToken token)
	{
		_invokes[invokeData.InvokeId] = invokeData;

		try
		{
			var result = await Start(externalServiceClass, new PersistedExternalServiceState(this, invokeData), token).ConfigureAwait(false);

			invokeData.End = WaitForCompletionAndRemoveStorage(invokeData, result);

			return new ExternalServiceResult(invokeData.End);
		}
		catch (Exception ex)
		{
			if (IsSuspendException(ex))
			{
				return new ExternalServiceResult(Task.FromException(ex));
			}

			await RemoveInvokeLogged(invokeData).ConfigureAwait(false);

			throw;
		}
	}

	private async Task WaitForCompletionAndRemoveStorage(PersistedInvokeData invokeData, ExternalServiceResult externalServiceResult)
	{
		try
		{
			await externalServiceResult.WaitForCompletion().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			if (!IsSuspendException(ex))
			{
				await RemoveInvokeLogged(invokeData).ConfigureAwait(false);
			}

			throw;
		}

		await RemoveInvokeLogged(invokeData).ConfigureAwait(false);
	}

	/// <summary>
	///     Nobody awaits the task that removes the invoke when it ended: a failure is told here. The invoke runs again after
	///     the next start.
	/// </summary>
	private async ValueTask RemoveInvokeLogged(PersistedInvokeData invokeData)
	{
		try
		{
			await RemoveInvoke(invokeData).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			if (Logger.IsEnabled(Level.Error))
			{
				await Logger.Write(
								Level.Error, InvokeNotRemovedEventId,
								$@"The end of the invoke is not written: it runs again after a restart. InvokeId: [{invokeData.InvokeId:@invokeId}], Type: [{invokeData.Type.ToLogString():@type}].",
								ex)
							.ConfigureAwait(false);
			}

			throw;
		}
	}

	private static bool IsSuspendException(Exception exception) => exception is ExternalServiceSuspendedException;

	private static PersistedInvokeData CreatePersistedInvokeData(ExternalServiceClass externalServiceClass)
	{
		IExternalServiceInvokeId invokeId = externalServiceClass;
		IExternalServiceType type = externalServiceClass;
		IExternalServiceSource source = externalServiceClass;
		IExternalServiceParameters parameters = externalServiceClass;

		return new PersistedInvokeData(invokeId.InvokeId, type.Type, source.Source, source.RawContent, source.Content, parameters.Parameters);
	}

	private async ValueTask AddInvoke(PersistedInvokeData invokeData, CancellationToken token)
	{
		await _lock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			AppendAdded(invokeData);

			await _log.Commit().ConfigureAwait(false);
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>The record of the invoke; the records of its state and of its removal refer to it by its number.</summary>
	private void AppendAdded(PersistedInvokeData invokeData)
	{
		invokeData.RefId = _log.Count;

		var record = _log.Append((int)RecordType.Added);
		invokeData.Store(record.Nested(InvokeKey));
		record.AddDataModelValue(StateKey, invokeData.State);
	}

	/// <summary>Writes the new state of a running invoke; it is restored with the invoke and dropped with it.</summary>
	internal async ValueTask StoreState(PersistedInvokeData invokeData, DataModelList state)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var record = _log.Append((int)RecordType.StateSet);
			record.Add(RefIdKey, invokeData.RefId);
			record.AddDataModelValue(StateKey, new DataModelValue(state));

			await _log.Commit().ConfigureAwait(false);

			invokeData.State = new DataModelValue(state);
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>Removed once: an invoke the machine cancelled is removed again when its service ended.</summary>
	private async ValueTask RemoveInvoke(PersistedInvokeData invokeData)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			if (!_invokes.TryGetValue(invokeData.InvokeId, out var keptInvoke) || !ReferenceEquals(keptInvoke, invokeData))
			{
				return;
			}

			_log.Append((int)RecordType.Removed).Add(RefIdKey, invokeData.RefId);

			await _log.Commit().ConfigureAwait(false);

			_invokes.TryRemove(new KeyValuePair<InvokeId, PersistedInvokeData>(invokeData.InvokeId, invokeData));
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>
	///     Returns when the end of every invoke is written: the state machine may know already that an invoke has ended, and
	///     without its record the next host would start that invoke again. The disposal of its scope ends a service that still
	///     runs.
	/// </summary>
	protected override async ValueTask DisposeAsyncCore()
	{
		try
		{
			await base.DisposeAsyncCore().ConfigureAwait(false);
		}
		finally
		{
			foreach (var invokeData in _invokes.Values)
			{
				// Only its end matters here: its failure is logged where it happened.
				await Task.WhenAny(invokeData.End).ConfigureAwait(false);
			}
		}
	}

	private enum RecordType
	{
		Added = 1,

		Removed = 2,

		StateSet = 5
	}
}
