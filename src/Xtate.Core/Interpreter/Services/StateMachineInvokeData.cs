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

namespace Xtate.Interpreter.Services;

/// <summary>
///     The invoke data of one state machine, kept in memory. A new value replaces the old one whole (a constant copy), so
///     a
///     reader always sees a complete object.
/// </summary>
[InstantiatedByIoC]
public class StateMachineInvokeData : IStateMachineInvokeData
{
	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	private DataModelList? _invokeData;

	/// <summary>The invoke data the machine starts with; none when the machine was not created by <c>&lt;invoke&gt;</c>.</summary>
	public required IStateMachineInheritedInvokeData? StateMachineInheritedInvokeData
	{
		[SetByIoC] init => _invokeData = value?.InheritedInvokeData is { Type: DataModelValueType.List } inherited ? inherited.AsConstant().AsList() : null;
	}

#region Interface IStateMachineInvokeData

	public async ValueTask SetInvokeDataProperty(string property, DataModelValue value)
	{
		Infra.Requires(property);

		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var invokeData = With(Volatile.Read(ref _invokeData), property, value);

			await Store(invokeData).ConfigureAwait(false);

			Volatile.Write(ref _invokeData, invokeData);
		}
		finally
		{
			_lock.Release();
		}
	}

	public DataModelValue InvokeData => Volatile.Read(ref _invokeData) is { } invokeData ? new DataModelValue(invokeData) : DataModelValue.Undefined;

#endregion

	/// <summary>Replaces the invoke data, for a derived class that restores them before the machine runs.</summary>
	protected void Restore(DataModelList invokeData) => Volatile.Write(ref _invokeData, invokeData);

	/// <summary>Called with the new invoke data before anyone can read them.</summary>
	protected virtual ValueTask Store(DataModelList invokeData) => default;

	private static DataModelList With(DataModelList? invokeData, string property, DataModelValue value)
	{
		var result = new DataModelList();

		if (invokeData is not null)
		{
			foreach (var keyValue in invokeData.KeyValues)
			{
				if (keyValue.Key is { } key && !string.Equals(key, property, StringComparison.Ordinal))
				{
					result.Add(key, keyValue.Value);
				}
			}
		}

		result.Add(property, value);

		return new DataModelValue(result).AsConstant().AsList();
	}
}
