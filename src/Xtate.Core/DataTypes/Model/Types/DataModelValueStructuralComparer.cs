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

namespace Xtate.DataTypes;

internal sealed class DataModelValueStructuralComparer(bool compareMetadata) : IEqualityComparer<DataModelValue>
{
	private const int MaxHashDepth = 8;

#region Interface IEqualityComparer<DataModelValue>

	public bool Equals(DataModelValue x, DataModelValue y)
	{
		HashSet<ListPair>? visited = null;

		return ValueEquals(x, y, ref visited);
	}

	public int GetHashCode(DataModelValue value) => GetValueHashCode(value, MaxHashDepth);

#endregion

	private bool ValueEquals(in DataModelValue x, in DataModelValue y, ref HashSet<ListPair>? visited) =>
		x.AsListOrDefault() is { } xList && y.AsListOrDefault() is { } yList
			? ListEquals(xList, yList, ref visited)
			: x.Equals(y);

	private bool ListEquals(DataModelList x, DataModelList y, ref HashSet<ListPair>? visited)
	{
		if (ReferenceEquals(x, y))
		{
			return true;
		}

		if (x.Count != y.Count)
		{
			return false;
		}

		visited ??= [];

		// The pair is already being compared further up the stack (cyclic structure), so treat it as equal here
		if (!visited.Add(new ListPair(x, y)))
		{
			return true;
		}

		if (compareMetadata && !MetadataEquals(x.GetMetadata(), y.GetMetadata(), ref visited))
		{
			return false;
		}

		for (var i = 0; i < x.Count; i++)
		{
			x.TryGet(i, out var xEntry);
			y.TryGet(i, out var yEntry);

			if (!string.Equals(xEntry.Key, yEntry.Key, StringComparison.Ordinal))
			{
				return false;
			}

			if (compareMetadata && !MetadataEquals(xEntry.Metadata, yEntry.Metadata, ref visited))
			{
				return false;
			}

			if (!ValueEquals(xEntry.Value, yEntry.Value, ref visited))
			{
				return false;
			}
		}

		return true;
	}

	private bool MetadataEquals(DataModelList? x, DataModelList? y, ref HashSet<ListPair>? visited) => x is null || y is null ? x is null && y is null : ListEquals(x, y, ref visited);

	private static int GetValueHashCode(in DataModelValue value, int depth)
	{
		if (value.AsListOrDefault() is not { } list)
		{
			return value.GetHashCode();
		}

		var hashCode = new HashCode();
		hashCode.Add(list.Count);

		if (depth > 0)
		{
			for (var i = 0; i < list.Count; i++)
			{
				list.TryGet(i, out var entry);

				hashCode.Add(entry.Key);
				hashCode.Add(GetValueHashCode(entry.Value, depth - 1));
			}
		}

		return hashCode.ToHashCode();
	}

	private readonly struct ListPair(DataModelList x, DataModelList y) : IEquatable<ListPair>
	{
		private readonly DataModelList _x = x;

		private readonly DataModelList _y = y;

	#region Interface IEquatable<ListPair>

		public bool Equals(ListPair other) => ReferenceEquals(_x, other._x) && ReferenceEquals(_y, other._y);

	#endregion

		public override bool Equals(object? obj) => obj is ListPair other && Equals(other);

		public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(_x), RuntimeHelpers.GetHashCode(_y));
	}
}
