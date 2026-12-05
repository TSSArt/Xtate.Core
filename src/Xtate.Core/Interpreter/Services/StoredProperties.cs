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
///     An object the runtime keeps for C# code, set one property at a time. A new value replaces the old object whole (a
///     constant copy), so a reader always sees a complete object; it is seen only after <see cref="Store" /> returned.
///     Concurrent changes are applied one after the other.
/// </summary>
public abstract class StoredProperties
{
	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	private volatile DataModelList? _properties;

	/// <summary>A constant <see cref="DataModelList" />, or <see cref="DataModelValue.Undefined" /> when nothing was set.</summary>
	protected DataModelValue Properties => _properties is { } properties ? new DataModelValue(properties) : DataModelValue.Undefined;

	/// <summary>Sets one property, keeping the others.</summary>
	protected async ValueTask SetProperty(string property, DataModelValue value) => await UpdateProperty(property, _ => (value, true)).ConfigureAwait(false);

	/// <summary>
	///     Replaces one property with what <paramref name="update" /> makes of its value, keeping the others, and returns the
	///     result <paramref name="update" /> gives. No other change of the object runs between the read and the write.
	/// </summary>
	protected async ValueTask<TResult> UpdateProperty<TResult>(string property, Func<DataModelValue, (DataModelValue Value, TResult Result)> update)
	{
		Infra.Requires(property);
		Infra.Requires(update);

		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			var (value, result) = update(Properties[property]);

			var properties = With(_properties, property, value);

			await Store(properties).ConfigureAwait(false);

			_properties = properties;

			return result;
		}
		finally
		{
			_lock.Release();
		}
	}

	/// <summary>Replaces the object, for the start values and for a derived class that restores them before anyone reads them.</summary>
	protected void Restore(DataModelValue properties) => _properties = properties is { Type: DataModelValueType.List } ? properties.AsConstant().AsList() : null;

	/// <summary>Called with the new object before anyone can read it.</summary>
	protected virtual ValueTask Store(DataModelList properties) => default;

	private static DataModelList With(DataModelList? properties, string property, DataModelValue value)
	{
		var result = new DataModelList();

		if (properties is not null)
		{
			foreach (var keyValue in properties.KeyValues)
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
