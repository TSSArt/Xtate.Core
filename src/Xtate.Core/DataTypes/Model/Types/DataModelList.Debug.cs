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

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Xtate.DataTypes;

[DebuggerTypeProxy(typeof(DebugView))]
[DebuggerDisplay(value: "Count = {" + nameof(Count) + "}")]
public partial class DataModelList : ISpanFormattable
{
	private const int MaxFormatDepth = 64;

#region Interface IFormattable

	/// <summary>A list inside of itself, and one nested deeper than 64 levels, is written as <c>[...]</c> or <c>{...}</c>.</summary>
	public string ToString(string? format, IFormatProvider? formatProvider)
	{
		var sb = new StringBuilder();
		AppendTo(sb, formatProvider, []);

		return sb.ToString();
	}

#endregion

#region Interface ISpanFormattable

	public bool TryFormat(Span<char> destination,
						  out int charsWritten,
						  ReadOnlySpan<char> format,
						  IFormatProvider? formatProvider) =>
		ToString(format: null, formatProvider).TryCopyTo(destination, out charsWritten);

#endregion

	/// <param name="path">The lists that are being written: this one and those around it.</param>
	private void AppendTo(StringBuilder sb, IFormatProvider? formatProvider, HashSet<DataModelList> path)
	{
		var isArray = IsArray;

		if (path.Count == MaxFormatDepth || !path.Add(this))
		{
			sb.Append(isArray ? @"[...]" : @"{...}");

			return;
		}

		var addDelimiter = false;

		sb.Append(isArray ? '[' : '{');

		foreach (var keyValue in KeyValues)
		{
			if (addDelimiter)
			{
				sb.Append(',');
			}
			else
			{
				addDelimiter = true;
			}

			if (!isArray)
			{
				sb.Append(keyValue.Key).Append('=');
			}

			if (keyValue.Value.AsListOrDefault() is { } list)
			{
				list.AppendTo(sb, formatProvider, path);
			}
			else
			{
				sb.Append(keyValue.Value.ToString(format: null, formatProvider));
			}
		}

		sb.Append(isArray ? ']' : '}');

		path.Remove(this);
	}

	public override string ToString() => ToString(format: null, CultureInfo.CurrentCulture);

	[ExcludeFromCodeCoverage]
	[DebuggerDisplay(value: "{" + nameof(Value) + "}", Name = "{" + nameof(IndexKey) + ",nq}")]
	private readonly struct DebugIndexKeyValue(in Entry entry)
	{
		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private readonly Entry _entry = entry;

		[DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
		private DataModelValue Value => _entry.Value;

		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private string IndexKey => _entry.Key ?? @"[" + _entry.Index + @"]";

		[UsedImplicitly]
		[SuppressMessage(category: "ReSharper", checkId: "InconsistentNaming")]
		[SuppressMessage(category: "Style", checkId: "IDE1006:Naming Styles")]
		public ItemInfo __ItemInfo__ => new(_entry);
	}

	[ExcludeFromCodeCoverage]
	[DebuggerDisplay(value: "Index = {" + nameof(Index) + "}, Access = {" + nameof(Access) + "}, Metadata = {" + nameof(MetadataNote) + ",nq}")]
	private readonly struct ItemInfo(in Entry entry)
	{
		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private readonly Entry _entry = entry;

		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private int Index => _entry.Index;

		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private DataModelAccess Access => _entry.Access;

		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private string MetadataNote => _entry.Metadata is not null ? @"{...}" : @"null";

		[UsedImplicitly]
		public DataModelList? Metadata => _entry.Metadata;
	}

	[ExcludeFromCodeCoverage]
	[DebuggerDisplay(value: "Access = {" + nameof(Access) + "}, Metadata = {" + nameof(MetadataNote) + ",nq}")]
	private readonly struct ListInfo(DataModelList dataModelList)
	{
		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private readonly DataModelList _dataModelList = dataModelList;

		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private string MetadataNote => _dataModelList.GetMetadata() is not null ? @"{...}" : @"null";

		[DebuggerBrowsable(DebuggerBrowsableState.Never)]
		private DataModelAccess Access => _dataModelList.Access;

		[UsedImplicitly]
		public DataModelList? Metadata => _dataModelList.GetMetadata();
	}

	[ExcludeFromCodeCoverage]
	private class DebugView(DataModelList dataModelList)
	{
		[UsedImplicitly]
		[DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
		public DebugIndexKeyValue[] Items => [.. dataModelList.Entries.Select(entry => new DebugIndexKeyValue(entry))];

		[UsedImplicitly]
		[SuppressMessage(category: "ReSharper", checkId: "InconsistentNaming")]
		[SuppressMessage(category: "Style", checkId: "IDE1006:Naming Styles")]
		public ListInfo __ListInfo__ => new(dataModelList);
	}
}
