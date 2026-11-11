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

/// <summary>
///     Ordered list of values with optional, possibly repeating, keys. Represents both JSON objects/arrays and XML element
///     content.
/// </summary>
/// <remarks>
///     Enumerators do not detect modification: they keep enumerating the count and storage the list had when enumeration
///     started, so items added or removed during enumeration may be missed or seen as stale values.
/// </remarks>
public sealed partial class DataModelList
{
	public delegate void ChangeHandler(ChangeAction action, in Entry entry);

	public enum ChangeAction
	{
		Append,

		SetAt,

		InsertAt,

		RemoveAt,

		SetCsKey,

		SetCiKey,

		SetCount,

		SetMetadata,

		Reset
	}

	private const int CaseInsensitiveBit = 0x10;

	private const int AccessMask = 0xF;

	private const int AccessConstant = (int)DataModelAccess.Constant;

	private const int AccessReadOnly = (int)DataModelAccess.ReadOnly;

	private const int MaxCount = 0x7FFFFFC7; // Array.MaxLength

	private const string TypeMetaKey = @"__type";

	private const string ObjectMetaValue = @"obj";

	private const string ArrayMetaValue = @"arr";

	public static readonly DataModelList Empty = new(DataModelAccess.Constant);

	private static readonly ValueAdapter ValueAdapterInstance = new();

	private static readonly KeyValueAdapter KeyValueAdapterInstance = new();

	private static readonly MetaValueAdapter MetaValueAdapterInstance = new();

	private static readonly KeyMetaValueAdapter KeyMetaValueAdapterInstance = new();

	// Declared after the adapters: static fields are initialized in declaration order, and these lists add metadata items.
	public static readonly DataModelList EmptyObjectMetaType = CreateEmptyWithMetaType(ObjectMetaValue);

	public static readonly DataModelList EmptyArrayMetaType = CreateEmptyWithMetaType(ArrayMetaValue);

	private Array _array;

	private int _count;

	private int _flags;

	private DataModelList? _metadata;

	public DataModelList() : this(DataModelAccess.Writable) { }

	public DataModelList(bool caseInsensitive) : this(DataModelAccess.Writable, caseInsensitive) { }

	internal DataModelList(DataModelAccess access, bool caseInsensitive = false)
	{
		_flags = caseInsensitive ? (int)access | CaseInsensitiveBit : (int)access;
		_array = Array.Empty<DataModelValue>();
	}

	public bool CaseInsensitive => (_flags & CaseInsensitiveBit) != 0;

	public bool HasItemAccess
	{
		get
		{
			CreateArgs(out var args);

			return args.Adapter.IsAccessAvailable();
		}
	}

	public bool HasKeys
	{
		get
		{
			if (_count == 0 || _array.Length == 0)
			{
				return false;
			}

			CreateArgs(out var args);

			if (args.Adapter.IsKeyAvailable())
			{
				for (args.Index = 0; args.Index < args.StoredCount; args.Index++)
				{
					args.Adapter.ReadToArgsByIndex(ref args);

					if (args.HashKey.Key is not null)
					{
						return true;
					}
				}
			}

			return false;
		}
	}

	public DataModelAccess Access
	{
		get => (DataModelAccess)(_flags & AccessMask);

		internal set
		{
			var access = Access;

			if (value == access)
			{
				return;
			}

			if (value == DataModelAccess.ReadOnly && access == DataModelAccess.Writable)
			{
				_flags = CaseInsensitive ? AccessReadOnly | CaseInsensitiveBit : AccessReadOnly;

				return;
			}

			if (value == DataModelAccess.Constant)
			{
				_flags = CaseInsensitive ? AccessConstant | CaseInsensitiveBit : AccessConstant;

				if (_count > 0 && _array.Length > 0)
				{
					CreateArgs(out var args);

					for (args.Index = 0; args.Index < args.StoredCount; args.Index++)
					{
						args.Adapter.ReadToArgsByIndex(ref args);
						args.Value.MakeDeepConstant();
						args.Meta.Metadata?.MakeDeepConstant();
					}
				}

				_metadata?.MakeDeepConstant();

				return;
			}

			Infra.Fail(Resources.Exception_AccessCantBeChanged);
		}
	}

	public KeyEnumerable Keys => new(this);

	public ValueEnumerable Values => new(this);

	public KeyValueEnumerable KeyValues => new(this);

	public KeyValuePairEnumerable KeyValuePairs => new(this);

	public EntryEnumerable Entries => new(this);

	public bool IsArrayMetaType => GetMetadata()?[TypeMetaKey, caseInsensitive: false] == ArrayMetaValue;

	public bool IsObjectMetaType => GetMetadata()?[TypeMetaKey, caseInsensitive: false] == ObjectMetaValue;

	public bool IsArray =>
		GetMetadata()?[TypeMetaKey, caseInsensitive: false].AsStringOrDefault() switch
		{
			ArrayMetaValue  => true,
			ObjectMetaValue => false,
			_               => _count > 0 && !HasKeys
		};

	public bool IsObject =>
		GetMetadata()?[TypeMetaKey, caseInsensitive: false].AsStringOrDefault() switch
		{
			ObjectMetaValue => true,
			ArrayMetaValue  => false,
			_               => _count > 0 && HasKeys
		};

#region Interface ICollection<DataModelValue>

	public void Clear() => ClearItems(DataModelAccess.Writable, throwOnDeny: true);

	[SuppressMessage(category: "ReSharper", checkId: "ConvertToAutoPropertyWithPrivateSetter")]
	public int Count => _count;

#endregion

	/// <summary>
	///     Marks the list as a JSON object in its metadata. The mark is read-only: only <see cref="SetMetaTypeAsArray" /> and
	///     <see cref="ClearMetaType" /> can change it. Other metadata entries are kept.
	/// </summary>
	public void SetMetaTypeAsObject() => SetMetaType(ObjectMetaValue);

	/// <summary>
	///     Marks the list as a JSON array in its metadata. The mark is read-only: only <see cref="SetMetaTypeAsObject" /> and
	///     <see cref="ClearMetaType" /> can change it. Other metadata entries are kept.
	/// </summary>
	public void SetMetaTypeAsArray() => SetMetaType(ArrayMetaValue);

	/// <summary>
	///     Removes the JSON object or array mark from the metadata. Other metadata entries are kept; metadata left empty is
	///     removed.
	/// </summary>
	public void ClearMetaType()
	{
		EnsureMetadataCanBeSet();

		if (_metadata is not { } metadata || !metadata.TryGet(TypeMetaKey, caseInsensitive: false, out _))
		{
			return;
		}

		metadata = GetWritableMetadata(metadata);

		while (metadata.TryGet(TypeMetaKey, caseInsensitive: false, out var entry))
		{
			metadata.RemoveInternal(entry.Index);
		}

		SetMetadata(metadata.Count > 0 ? metadata : null);
	}

	private static DataModelList CreateEmptyWithMetaType(string metaType)
	{
		var list = new DataModelList();
		list.SetMetaType(metaType);
		list.MakeDeepConstant();

		return list;
	}

	private void SetMetaType(string typeMetaValue)
	{
		EnsureMetadataCanBeSet();

		DataModelList metadata;

		if (_metadata is null)
		{
			metadata = new DataModelList();
			metadata.AddInternal(TypeMetaKey, typeMetaValue, DataModelAccess.ReadOnly);
		}
		else
		{
			metadata = GetWritableMetadata(_metadata);
			metadata.SetInternal(TypeMetaKey, caseInsensitive: false, typeMetaValue, DataModelAccess.ReadOnly);
		}

		SetMetadata(metadata);
	}

	private void EnsureMetadataCanBeSet()
	{
		if (!CanSetMetadata())
		{
			throw new InvalidOperationException(Resources.Exception_ObjectCanNotBeModified);
		}
	}

	private static DataModelList GetWritableMetadata(DataModelList metadata) => metadata.Access == DataModelAccess.Constant ? metadata.CloneAsWritable() : metadata;

	public DataModelList CloneAsWritable() => DeepClone(DataModelAccess.Writable);

	public DataModelList CloneAsReadOnly() => DeepClone(DataModelAccess.ReadOnly);

	public DataModelList AsConstant() => DeepClone(DataModelAccess.Constant);

	public ValueByKeyEnumerable ListValues(string key, bool caseInsensitive) => new(this, key, caseInsensitive);

	public KeyValueByKeyEnumerable ListKeyValues(string key, bool caseInsensitive) => new(this, key, caseInsensitive);

	public EntryByKeyEnumerable ListEntries(string key, bool caseInsensitive) => new(this, key, caseInsensitive);

	public DataModelList? GetMetadata() => _metadata;

	public DataModelList? GetMetadata(string key) => TryGet(key, CaseInsensitive, out var entry) ? entry.Metadata : null;

	public DataModelList? GetMetadata(int index) => TryGet(index, out var entry) ? entry.Metadata : null;

	public void SetMetadata(string key, DataModelList? metadata)
	{
		if (TryGet(key, CaseInsensitive, out var entry))
		{
			Set(entry.Index, entry.Key, entry.Value, metadata);
		}
		else
		{
			Add(key, DataModelValue.Undefined, metadata);
		}
	}

	public void SetMetadata(int index, DataModelList? metadata)
	{
		if (TryGet(index, out var entry))
		{
			Set(index, entry.Key, entry.Value, metadata);
		}
		else
		{
			Set(index, key: null, DataModelValue.Undefined, metadata);
		}
	}

	public bool TryGet(int index, out Entry entry)
	{
		if (index < 0) throw new ArgumentOutOfRangeException(nameof(index), Resources.Exception_IndexValueMustBeNonNegativeInteger);

		if (index >= _count)
		{
			entry = default;

			return false;
		}

		if (index >= _array.Length)
		{
			entry = new Entry(index);

			return true;
		}

		CreateArgs(out var args);
		args.Index = index;

		args.Adapter.GetEntryByIndex(ref args, out entry);

		return true;
	}

	public bool TryGet(string key, bool caseInsensitive, out Entry entry)
	{
		if (_count > 0 && _array.Length > 0)
		{
			CreateArgs(out var args);
			args.Key = key;

			if (UseHash(caseInsensitive))
			{
				FindNextKey(ref args, caseInsensitive, GetHashCodeForKey(args.Key));
			}
			else
			{
				FindNextKey(ref args, caseInsensitive);
			}

			if (args.Index < args.StoredCount)
			{
				entry = new Entry(args.Index, args.HashKey.Key, args.Value, args.Meta.Access, args.Meta.Metadata);

				return true;
			}
		}

		entry = default;

		return false;
	}

	public void Set(string key,
					bool caseInsensitive,
					DataModelValue value,
					DataModelList? metadata)
	{
		CreateArgs(out var args);
		args.Key = key;
		args.Value = value;
		args.Meta = new Meta(DataModelAccess.Writable, metadata);

		SetKey(ref args, caseInsensitive, DataModelAccess.Writable, throwOnDeny: true);
	}

	public void Set(int index,
					string? key,
					DataModelValue value,
					DataModelList? metadata)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;
		args.Value = value;
		args.Meta = new Meta(DataModelAccess.Writable, metadata);

		if (key is not null)
		{
			args.HashKey = CreateHashKey(key);
		}

		SetItem(ref args, DataModelAccess.Writable, throwOnDeny: true);
	}

	public void Insert(int index,
					   string? key,
					   DataModelValue value,
					   DataModelList? metadata)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;
		args.Value = value;
		args.Meta = new Meta(DataModelAccess.Writable, metadata);

		if (key is not null)
		{
			args.HashKey = CreateHashKey(key);
		}

		InsertItem(ref args, DataModelAccess.Writable, throwOnDeny: true);
	}

	public void Add(string? key, DataModelValue value, DataModelList? metadata)
	{
		CreateArgs(out var args);

		args.Value = value;
		args.Meta = new Meta(DataModelAccess.Writable, metadata);

		if (key is not null)
		{
			args.HashKey = CreateHashKey(key);
		}

		AddItem(ref args, DataModelAccess.Writable, throwOnDeny: true);
	}

	public bool Remove(int index)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;

		return RemoveAtItem(ref args, DataModelAccess.Writable, throwOnDeny: true);
	}

	public void SetMetadata(DataModelList? metadata) => SetMetadata(metadata, DataModelAccess.Writable, throwOnDeny: true);

	public void SetLength(int length)
	{
		if (length < 0) throw new ArgumentOutOfRangeException(nameof(length), Resources.Exception_ValueMustBeNonNegativeInteger);

		SetLengthItems(length, DataModelAccess.Writable, throwOnDeny: true);
	}

	private bool UseHash(bool caseInsensitive) => CaseInsensitive || !caseInsensitive;

	private bool MoveNextKey(ref Args args, bool caseInsensitive, int hash)
	{
		if (UseHash(caseInsensitive))
		{
			FindNextKey(ref args, caseInsensitive, hash);
		}
		else
		{
			FindNextKey(ref args, caseInsensitive);
		}

		if (args.Index < args.StoredCount)
		{
			return true;
		}

		args.Index = _count;

		return false;
	}

	private static void FindNextKey(ref Args args, bool caseInsensitive)
	{
		if (!args.Adapter.IsKeyAvailable())
		{
			args.Index = args.StoredCount;

			return;
		}

		var comparer = caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		for (; args.Index < args.StoredCount; args.Index++)
		{
			args.Adapter.ReadToArgsByIndex(ref args);

			if (comparer.Equals(args.HashKey.Key, args.Key))
			{
				return;
			}
		}
	}

	private static void FindNextKey(ref Args args, bool caseInsensitive, int hash)
	{
		if (!args.Adapter.IsKeyAvailable())
		{
			args.Index = args.StoredCount;

			return;
		}

		var comparer = caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		for (; args.Index < args.StoredCount; args.Index++)
		{
			args.Adapter.ReadToArgsByIndex(ref args);

			if (args.HashKey.Hash != hash)
			{
				continue;
			}

			if (comparer.Equals(args.HashKey.Key, args.Key))
			{
				return;
			}
		}
	}

	internal bool NextEntry(ref int cursor, out Entry entry)
	{
		if (cursor < _count)
		{
			cursor++;

			if (0 <= cursor && cursor < _count)
			{
				GetEntry(cursor, out entry);

				return true;
			}
		}

		entry = default;

		return false;
	}

	internal bool PreviousEntry(ref int cursor, out Entry entry)
	{
		if (cursor >= 0)
		{
			cursor--;

			if (0 <= cursor && cursor < _count)
			{
				GetEntry(cursor, out entry);

				return true;
			}
		}

		entry = default;

		return false;
	}

	private void GetEntry(int index, out Entry entry)
	{
		CreateArgs(out var args);

		if (index < args.StoredCount)
		{
			args.Index = index;
			args.Adapter.GetEntryByIndex(ref args, out entry);
		}
		else
		{
			entry = new Entry(index);
		}
	}

	public event ChangeHandler? Change;

	public void MakeReadOnly() => Access = DataModelAccess.ReadOnly;

	public void MakeDeepConstant() => Access = DataModelAccess.Constant;

	public bool CanAdd()
	{
		CreateArgs(out var args);

		return AddItem(ref args, DataModelAccess.Constant, throwOnDeny: false);
	}

	public bool CanClear() => ClearItems(DataModelAccess.Constant, throwOnDeny: false);

	public bool CanInsert(int index)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;

		return InsertItem(ref args, DataModelAccess.Constant, throwOnDeny: false);
	}

	public bool CanRemove(int index)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;

		return RemoveAtItem(ref args, DataModelAccess.Constant, throwOnDeny: false);
	}

	public bool CanSet(int index)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;

		return SetItem(ref args, DataModelAccess.Constant, throwOnDeny: false);
	}

	public bool CanSet(string key, bool caseInsensitive)
	{
		CreateArgs(out var args);
		args.Key = key;

		return SetKey(ref args, caseInsensitive, DataModelAccess.Constant, throwOnDeny: false);
	}

	public bool CanSetLength(int length)
	{
		Infra.RequiresNonNegative(length);

		return SetLengthItems(length, DataModelAccess.Constant, throwOnDeny: false);
	}

	public bool CanSetMetadata() => SetMetadata(metadata: null, DataModelAccess.Constant, throwOnDeny: false);

	internal bool AddInternal(string? key,
							  in DataModelValue value,
							  DataModelAccess access,
							  DataModelList? metadata = null,
							  bool throwOnDeny = true)
	{
		CreateArgs(out var args);
		args.Value = value;
		args.Meta = new Meta(access, metadata);

		if (key is not null)
		{
			args.HashKey = CreateHashKey(key);
		}

		return AddItem(ref args, DataModelAccess.ReadOnly, throwOnDeny);
	}

	internal bool ClearInternal(bool throwOnDeny = true) => ClearItems(DataModelAccess.ReadOnly, throwOnDeny);

	internal bool InsertInternal(int index,
								 string? key,
								 in DataModelValue value,
								 DataModelAccess access,
								 DataModelList? metadata = null,
								 bool throwOnDeny = true)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;
		args.Value = value;
		args.Meta = new Meta(access, metadata);

		if (key is not null)
		{
			args.HashKey = CreateHashKey(key);
		}

		return InsertItem(ref args, DataModelAccess.ReadOnly, throwOnDeny);
	}

	internal bool RemoveInternal(int index, bool throwOnDeny = true)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;

		return RemoveAtItem(ref args, DataModelAccess.ReadOnly, throwOnDeny);
	}

	internal bool SetInternal(string key,
							  bool caseInsensitive,
							  in DataModelValue value,
							  DataModelAccess access,
							  DataModelList? metadata = null,
							  bool throwOnDeny = true)
	{
		CreateArgs(out var args);
		args.Key = key;
		args.Value = value;
		args.Meta = new Meta(access, metadata);

		return SetKey(ref args, caseInsensitive, DataModelAccess.ReadOnly, throwOnDeny);
	}

	internal bool SetInternal(int index,
							  string? key,
							  in DataModelValue value,
							  DataModelAccess access,
							  DataModelList? metadata = null,
							  bool throwOnDeny = true)
	{
		Infra.RequiresNonNegative(index);

		CreateArgs(out var args);
		args.Index = index;
		args.Value = value;
		args.Meta = new Meta(access, metadata);

		if (key is not null)
		{
			args.HashKey = CreateHashKey(key);
		}

		return SetItem(ref args, DataModelAccess.ReadOnly, throwOnDeny);
	}

	internal bool SetLengthInternal(int length, bool throwOnDeny = true)
	{
		Infra.RequiresNonNegative(length);

		return SetLengthItems(length, DataModelAccess.ReadOnly, throwOnDeny);
	}

	internal bool SetMetadataInternal(DataModelList? metadata, bool throwOnDeny = true) => SetMetadata(metadata, DataModelAccess.ReadOnly, throwOnDeny);

	private HashKey CreateHashKey(string key) => new(GetHashCodeForKey(key), key);

	private int GetHashCodeForKey(string key) => (CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).GetHashCode(key);

	private bool CheckAccess(ref Args args,
							 int start,
							 int end,
							 DataModelAccess requestedAccess,
							 bool throwOnDeny,
							 out bool result)
	{
		if (NoAccess(Access))
		{
			result = false;

			return true;
		}

		if (start >= args.StoredCount || end <= 0)
		{
			return result = requestedAccess == DataModelAccess.Constant;
		}

		if (end > args.StoredCount)
		{
			end = args.StoredCount;
		}

		if (start < end && args.Adapter.IsAccessAvailable())
		{
			var savedIndex = args.Index;

			for (args.Index = start; args.Index < end; args.Index++)
			{
				var access = args.Adapter.GetAccessByIndex(ref args);

				if (NoAccess(access))
				{
					args.Index = savedIndex;
					result = false;

					return true;
				}
			}

			args.Index = savedIndex;
		}

		return result = requestedAccess == DataModelAccess.Constant;

		bool NoAccess(DataModelAccess access)
		{
			if (access == DataModelAccess.Writable)
			{
				return false;
			}

			if (access != DataModelAccess.Constant && requestedAccess == DataModelAccess.ReadOnly)
			{
				return false;
			}

			if (throwOnDeny)
			{
				throw new InvalidOperationException(Resources.Exception_ObjectCanNotBeModified);
			}

			return true;
		}
	}

	private void OnChange(ChangeAction action, ref Args args)
	{
		if (Change is null)
		{
			return;
		}

		Entry entry;

		switch (action)
		{
			case ChangeAction.SetMetadata:
				entry = new Entry(args.Meta.Metadata);

				break;

			case ChangeAction.SetCount:
				entry = new Entry(args.Index);

				break;

			default:
				if (0 <= args.Index && args.Index < args.StoredCount)
				{
					args.Adapter.GetEntryByIndex(ref args, out entry);
				}
				else
				{
					entry = new Entry(args.Index);
				}

				break;
		}

		Change(action, entry);
	}

	private void EnsureTypeAndCapacity(ref Args args, int minCapacity)
	{
		var size = _array.Length;

		if (size < minCapacity)
		{
			size = size == 0 ? 4 : size * 2;
			size = size < minCapacity ? minCapacity : size;
		}

		_array = args.Adapter.EnsureArray(ref args, size);
	}

	private static bool IsCountAllowed(long count, bool throwOnDeny)
	{
		if (count <= MaxCount)
		{
			return true;
		}

		if (throwOnDeny)
		{
			// ReSharper disable once NotResolvedInText
			throw new ArgumentOutOfRangeException(paramName: @"index", Resources.Exception_ListSizeLimitExceeded);
		}

		return false;
	}

	private bool AddItem(ref Args args, DataModelAccess requestedAccess, bool throwOnDeny)
	{
		if (!IsCountAllowed(_count + 1L, throwOnDeny))
		{
			return false;
		}

		if (CheckAccess(ref args, start: 0, end: 0, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		EnsureTypeAndCapacity(ref args, _count + 1);

		args.Index = _count++;
		args.StoredCount = _count;

		args.Adapter.AssignItemByIndex(ref args);

		OnChange(ChangeAction.Append, ref args);

		return true;
	}

	private bool ClearItems(DataModelAccess requestedAccess, bool throwOnDeny)
	{
		CreateArgs(out var args);

		if (CheckAccess(ref args, start: 0, args.StoredCount, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		args.Index = 0;
		OnChange(ChangeAction.SetCount, ref args);

		Array.Clear(_array, index: 0, args.StoredCount);

		_count = 0;

		return true;
	}

	private bool RemoveAtItem(ref Args args, DataModelAccess requestedAccess, bool throwOnDeny)
	{
		if (CheckAccess(ref args, args.Index, args.StoredCount, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		if (args.Index >= _count)
		{
			return false;
		}

		OnChange(ChangeAction.RemoveAt, ref args);

		_count--;
		args.StoredCount--;

		if (args.Index <= args.StoredCount)
		{
			Array.Copy(_array, args.Index + 1, _array, args.Index, args.StoredCount - args.Index);

			args.Index = args.StoredCount;
			args.Value = default;
			args.HashKey = default;
			args.Meta = default;
			args.Adapter.AssignItemByIndex(ref args);
		}

		return true;
	}

	private bool InsertItem(ref Args args, DataModelAccess requestedAccess, bool throwOnDeny)
	{
		if (!IsCountAllowed(Math.Max(args.Index, _count) + 1L, throwOnDeny))
		{
			return false;
		}

		if (CheckAccess(ref args, args.Index, args.StoredCount, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		if (args.Index >= _count)
		{
			EnsureTypeAndCapacity(ref args, args.Index + 1);

			_count = args.Index + 1;
		}
		else
		{
			EnsureTypeAndCapacity(ref args, _count + 1);

			Array.Copy(_array, args.Index, _array, args.Index + 1, _count - args.Index);

			_count++;
		}

		args.StoredCount = _count;
		args.Adapter.AssignItemByIndex(ref args);

		OnChange(ChangeAction.InsertAt, ref args);

		return true;
	}

	private bool SetKey(ref Args args,
						bool caseInsensitive,
						DataModelAccess requestedAccess,
						bool throwOnDeny)
	{
		Infra.NotNull(args.Key);

		var findArgs = args;
		var hash = GetHashCodeForKey(args.Key);

		if (UseHash(caseInsensitive))
		{
			FindNextKey(ref findArgs, caseInsensitive, hash);
		}
		else
		{
			FindNextKey(ref findArgs, caseInsensitive);
		}

		if (CheckAccess(ref args, findArgs.Index, findArgs.Index + 1, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		OnChange(ChangeAction.Reset, ref findArgs);

		if (findArgs.Index < findArgs.StoredCount)
		{
			args.Index = findArgs.Index;
			args.HashKey = findArgs.HashKey;
		}
		else
		{
			args.HashKey = new HashKey(hash, args.Key);
			EnsureTypeAndCapacity(ref args, _count + 1);
			args.Index = _count++;
			args.StoredCount = _count;
		}

		args.Adapter.AssignItemByIndex(ref args);

		OnChange(caseInsensitive ? ChangeAction.SetCiKey : ChangeAction.SetCsKey, ref args);

		return true;
	}

	private bool SetItem(ref Args args, DataModelAccess requestedAccess, bool throwOnDeny)
	{
		if (!IsCountAllowed(args.Index + 1L, throwOnDeny))
		{
			return false;
		}

		if (CheckAccess(ref args, args.Index, args.Index + 1, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		if (args.Index >= _count)
		{
			EnsureTypeAndCapacity(ref args, args.Index + 1);

			_count = args.Index + 1;
			args.StoredCount = _count;
		}
		else
		{
			EnsureTypeAndCapacity(ref args, _count);
		}

		OnChange(ChangeAction.Reset, ref args);

		args.Adapter.AssignItemByIndex(ref args);

		OnChange(ChangeAction.SetAt, ref args);

		return true;
	}

	private bool SetLengthItems(int length, DataModelAccess requestedAccess, bool throwOnDeny)
	{
		if (!IsCountAllowed(length, throwOnDeny))
		{
			return false;
		}

		CreateArgs(out var args);
		args.Index = length;

		if (CheckAccess(ref args, length, args.StoredCount, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		OnChange(ChangeAction.SetCount, ref args);

		if (length < args.StoredCount)
		{
			Array.Clear(_array, length, args.StoredCount - length);
		}

		_count = length;

		return true;
	}

	private bool SetMetadata(DataModelList? metadata, DataModelAccess requestedAccess, bool throwOnDeny)
	{
		CreateArgs(out var args);
		args.Meta = new Meta(access: default, metadata);

		if (CheckAccess(ref args, start: 0, end: 0, requestedAccess, throwOnDeny, out var result))
		{
			return result;
		}

		OnChange(ChangeAction.SetMetadata, ref args);

		_metadata = metadata;

		return true;
	}

	private void CreateArgs(out Args args)
	{
		args = default;
		args.StoredCount = Math.Min(_count, _array.Length);

		switch (_array)
		{
			case HashKeyValue[] array:
				args.Adapter = KeyValueAdapterInstance;
				args.KeyValues = array;

				break;

			case DataModelValue[] array:
				args.Adapter = ValueAdapterInstance;
				args.Values = array;

				break;

			case KeyMetaValue[] array:
				args.Adapter = KeyMetaValueAdapterInstance;
				args.KeyMetaValues = array;

				break;

			case MetaValue[] array:
				args.Adapter = MetaValueAdapterInstance;
				args.MetaValues = array;

				break;

			default:
				throw Infra.Unmatched(_array?.GetType());
		}
	}

	internal DataModelList DeepClone(DataModelAccess targetAccess)
	{
		Dictionary<object, DataModelList>? map = null;

		return DeepCloneWithMap(targetAccess, ref map);
	}

	internal DataModelList DeepCloneWithMap(DataModelAccess targetAccess, ref Dictionary<object, DataModelList>? map)
	{
		if (targetAccess == DataModelAccess.Constant)
		{
			if (_count == 0 && _metadata is null)
			{
				return Empty;
			}

			if (Access == DataModelAccess.Constant)
			{
				return this;
			}
		}

		map ??= [];

		if (map.TryGetValue(this, out var value))
		{
			return value;
		}

		var clone = new DataModelList(targetAccess, CaseInsensitive);

		map[this] = clone;

		clone._metadata = _metadata?.DeepCloneWithMap(targetAccess, ref map);

		if (_count == 0)
		{
			return clone;
		}

		CreateArgs(out var args);

		Args cloneArgs = default;
		clone._array = args.Adapter.CreateArray(ref cloneArgs, _count);
		clone._count = _count;

		for (args.Index = 0; args.Index < args.StoredCount; args.Index++)
		{
			args.Adapter.ReadToArgsByIndex(ref args);

			cloneArgs.Index = args.Index;
			cloneArgs.HashKey = args.HashKey;
			cloneArgs.Value = args.Value.DeepCloneWithMap(targetAccess, ref map);
			cloneArgs.Meta = new Meta(args.Meta.Access, args.Meta.Metadata?.DeepCloneWithMap(targetAccess, ref map));

			args.Adapter.AssignItemByIndex(ref cloneArgs);
		}

		return clone;
	}
}
