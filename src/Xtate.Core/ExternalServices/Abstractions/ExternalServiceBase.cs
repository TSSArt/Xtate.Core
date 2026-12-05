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

using System.ComponentModel;
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC.Tools;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.ExternalServices;

public abstract class ExternalServiceBase : IExternalService, IEventDispatcher
{
	private readonly CancellationToken? _destroyToken;

	private readonly LazyTask<DataModelValue>? _lazyTask;

	private readonly ITaskMonitor? _taskMonitor;

	[SetByIoC]
	public required IExternalServiceSource ExternalServiceSourceBase
	{
		init
		{
			Source = value.Source;
			Content = value.Content;
			RawContent = value.RawContent;
		}
	}

	[SetByIoC]
	public required IExternalServiceParameters ExternalServiceParametersBase
	{
		init => Parameters = value.Parameters;
	}

	[SetByIoC]
	public required DisposeToken DisposeTokenBase
	{
		init
		{
			_destroyToken = value.Token;

			if (_taskMonitor is not null && _lazyTask is null)
			{
				_lazyTask = new LazyTask<DataModelValue>(Execute, _taskMonitor, _destroyToken.Value);
			}
		}
	}

	[SetByIoC]
	public required ITaskMonitor TaskMonitorBase
	{
		init
		{
			_taskMonitor = value;

			if (_destroyToken is not null && _lazyTask is null)
			{
				_lazyTask = new LazyTask<DataModelValue>(Execute, _taskMonitor, _destroyToken.Value);
			}
		}
	}

	protected Uri? Source { get; private init; }

	protected string? RawContent { get; private init; }

	protected DataModelValue Content { get; private init; }

	protected DataModelValue Parameters { get; private init; }

	protected CancellationToken DestroyToken => _destroyToken!.Value;

#region Interface IEventDispatcher

	ValueTask IEventDispatcher.Dispatch(IIncomingEvent incomingEvent, CancellationToken token) => Dispatch(incomingEvent, token);

#endregion

#region Interface IExternalService

	/// <summary>
	///     Nothing to do by default: the disposal of the scope, which follows, cancels <see cref="DestroyToken" />. A service
	///     that runs something with an end of its own (an invoked state machine) ends it here with the reason.
	/// </summary>
	public virtual ValueTask Destroy(Exception? reason = null) => default;

	ValueTask<DataModelValue> IExternalService.GetResult()
	{
		Infra.NotNull(_lazyTask);

		return new ValueTask<DataModelValue>(_lazyTask.Task);
	}

#endregion

	/// <summary>
	///     The work of the service. Once its invoke is destroyed, the result is cancelled, whatever the work still returns or
	///     throws.
	/// </summary>
	protected abstract ValueTask<DataModelValue> Execute();

	/// <summary>The parameter <paramref name="name" /> as a string; <c>null</c> when it has no string value.</summary>
	protected string? GetString([Localizable(false)] string name) => Parameters[name].AsStringOrDefault();

	/// <summary>The parameter <paramref name="name" /> as a string; a refusal when it has no string value.</summary>
	protected string GetRequiredString([Localizable(false)] string name) => GetString(name) ?? throw new InvalidOperationException(Res.Format(Resources.Exception_ParameterIsRequired, name));

	/// <summary>The parameter <paramref name="name" /> as an integer; a refusal when it is not a number or out of range.</summary>
	protected int GetRequiredInt([Localizable(false)] string name) =>
		Parameters[name] is { Type: DataModelValueType.Number } value
			? checked((int)value.AsNumber().ToDouble())
			: throw new InvalidOperationException(Res.Format(Resources.Exception_ParameterIsRequiredNumber, name));

	/// <summary>The parameter <paramref name="name" /> as a boolean; <paramref name="defaultValue" /> when it has no value.</summary>
	protected bool GetBool([Localizable(false)] string name, bool defaultValue = false) => Parameters[name] is { IsUndefinedOrNull: false } value ? value.AsBoolean() : defaultValue;

	/// <summary>
	///     The value of the parameter <paramref name="name" />, of any shape, as JSON text; <c>null</c> when it has no
	///     value.
	/// </summary>
	protected string? GetJson([Localizable(false)] string name) => Parameters[name] is { IsUndefinedOrNull: false } value ? DataModelConverter.ToJson(value) : null;

	/// <summary>
	///     Completes only when the invoke is destroyed, with <see cref="DataModelValue.Null" />: for a long-lived service
	///     whose
	///     invoke ends with the state that started it.
	/// </summary>
	protected async ValueTask<DataModelValue> WaitForDestroy()
	{
		try
		{
			await Task.Delay(Timeout.Infinite, DestroyToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (DestroyToken.IsCancellationRequested)
		{
			// destroyed
		}

		return DataModelValue.Null;
	}

	protected virtual ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token) => ValueTask.CompletedTask;
}
