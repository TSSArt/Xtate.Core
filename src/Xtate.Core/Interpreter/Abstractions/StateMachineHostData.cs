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

namespace Xtate.Interpreter;

/// <summary>Builds the host data of a state machine from the host data it inherits and the values given to it.</summary>
public static class StateMachineHostData
{
	/// <summary>
	///     The keys of <paramref name="inherited" />, with the values of <paramref name="values" /> over them key by key. A
	///     key
	///     that <paramref name="values" /> does not name keeps its inherited value. The result is constant.
	/// </summary>
	/// <param name="inherited">The host data of the parent: an object, or undefined or null for none.</param>
	/// <param name="values">The values given to the new machine: an object, or undefined or null to inherit everything.</param>
	/// <exception cref="ArgumentException">One of them is neither an object nor undefined or null.</exception>
	public static DataModelValue Combine(DataModelValue inherited, DataModelValue values)
	{
		var inheritedList = GetList(inherited, nameof(inherited));
		var valuesList = GetList(values, nameof(values));

		if (valuesList is null || valuesList.Count == 0)
		{
			return inheritedList is not null ? new DataModelValue(inheritedList).AsConstant() : DataModelValue.Undefined;
		}

		var result = new DataModelList();

		if (inheritedList is not null)
		{
			foreach (var keyValue in inheritedList.KeyValues)
			{
				if (keyValue.Key is { } key && !Contains(valuesList, key))
				{
					result.Add(key, keyValue.Value);
				}
			}
		}

		foreach (var keyValue in valuesList.KeyValues)
		{
			if (keyValue.Key is { } key)
			{
				result.Add(key, keyValue.Value);
			}
		}

		return new DataModelValue(result).AsConstant();
	}

	private static bool Contains(DataModelList list, string key) => list.TryGet(key, caseInsensitive: false, out _);

	private static DataModelList? GetList(DataModelValue value, string name) =>
		value.Type switch
		{
			DataModelValueType.Undefined or DataModelValueType.Null => null,
			DataModelValueType.List                                 => value.AsList(),
			_                                                       => throw new ArgumentException(Resources.Exception_HostDataMustBeObject, name)
		};
}
