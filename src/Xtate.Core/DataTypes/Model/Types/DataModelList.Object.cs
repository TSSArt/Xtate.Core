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

namespace Xtate.DataTypes;

public partial class DataModelList
{
	public DataModelValue this[[Localizable(false)] string key]
	{
		get
		{
			TryGet(key, CaseInsensitive, out var entry);

			return entry.Value;
		}

		set => Set(key, CaseInsensitive, value, metadata: null);
	}

	public DataModelValue this[[Localizable(false)] string key, bool caseInsensitive]
	{
		get
		{
			TryGet(key, caseInsensitive, out var entry);

			return entry.Value;
		}

		set => Set(key, caseInsensitive, value, metadata: null);
	}

	public void Add([Localizable(false)] string key, DataModelValue value)
	{
		if (key is null) throw new ArgumentNullException(nameof(key));

		Add(key, value, metadata: null);
	}

	public bool ContainsKey([Localizable(false)] string key) => TryGet(key, CaseInsensitive, out _);

	public bool ContainsKey([Localizable(false)] string key, bool caseInsensitive) => TryGet(key, caseInsensitive, out _);

	public bool RemoveFirst([Localizable(false)] string key) => RemoveFirst(key, CaseInsensitive);

	public bool RemoveFirst([Localizable(false)] string key, bool caseInsensitive)
	{
		if (TryGet(key, caseInsensitive, out var entry))
		{
			if (CanRemove(entry.Index))
			{
				Remove(entry.Index);
			}
			else
			{
				Set(entry.Index, key: null, DataModelValue.Undefined, metadata: null);
			}

			return true;
		}

		return false;
	}

	public bool RemoveAll([Localizable(false)] string key) => RemoveAll(key, CaseInsensitive);

	public bool RemoveAll([Localizable(false)] string key, bool caseInsensitive)
	{
		var comparer = caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
		var removed = false;

		// Iterate backwards so that removing an entry does not shift the indexes still to be visited
		for (var index = _count - 1; index >= 0; index--)
		{
			if (!TryGet(index, out var entry) || !comparer.Equals(entry.Key, key))
			{
				continue;
			}

			if (CanRemove(index))
			{
				Remove(index);
			}
			else
			{
				Set(index, key: null, DataModelValue.Undefined, metadata: null);
			}

			removed = true;
		}

		return removed;
	}
}
