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
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;

namespace Xtate.Persistence.Services;

/// <summary>
///     Keeps a list in its bucket as it is now: the access and case of the list, its metadata, its count and every entry
///     under its index. A change writes the keys of the entries it changes, so the bucket holds as many keys as the list
///     has entries, whatever number of changes it had.
/// </summary>
internal sealed class DataModelListPersistingController : DataModelPersistingController
{
	private readonly Bucket _bucket;

	private readonly DataModelList _list;

	private readonly DataModelReferenceTracker _referenceTracker;

	/// <summary>
	///     The count is stored once the list holds anything: a list that is restored without it was never stored, and the
	///     entries it has are written then.
	/// </summary>
	private bool _countStored;

	/// <summary>The count that is stored: the indexes from it on have no keys.</summary>
	private int _storedCount;

	public DataModelListPersistingController(in Bucket bucket, DataModelReferenceTracker referenceTracker, DataModelList dataModelList)
	{
		_bucket = bucket;
		_referenceTracker = referenceTracker ?? throw new ArgumentNullException(nameof(referenceTracker));
		_list = dataModelList ?? throw new ArgumentNullException(nameof(dataModelList));

		_countStored = bucket.TryGet(Key.Count, out _storedCount);

		if (_countStored)
		{
			dataModelList.Change += OnRestoreChange;
			Restore();
			dataModelList.Change -= OnRestoreChange;
		}
		else
		{
			StoreList();
		}

		dataModelList.Change += OnChange;
	}

	private void OnRestoreChange(DataModelList.ChangeAction action, in DataModelList.Entry entry)
	{
		switch (action)
		{
			case DataModelList.ChangeAction.RemoveAt:
			case DataModelList.ChangeAction.Reset:
				RemoveReferences(entry);

				break;

			case DataModelList.ChangeAction.Append:
			case DataModelList.ChangeAction.SetAt:
			case DataModelList.ChangeAction.InsertAt:
			case DataModelList.ChangeAction.SetCsKey:
			case DataModelList.ChangeAction.SetCiKey:
				AddReferences(entry);

				break;

			case DataModelList.ChangeAction.SetCount:
				foreach (var item in _list.Entries)
				{
					if (item.Index >= entry.Index)
					{
						RemoveReferences(item);
					}
				}

				break;

			case DataModelList.ChangeAction.SetMetadata:
				break;

			default:
				throw Infra.Unmatched(action);
		}
	}

	/// <summary>
	///     Sets every stored entry at its index. A list that is restored over a prefilled one (for example, the state
	///     machine arguments, which are read from their own record on resume) keeps its entries that are not writable,
	///     which are stored at the same indexes; its writable entries are cleared first, so their keys are not found twice.
	/// </summary>
	private void Restore()
	{
		ClearWritableEntries();

		var metadata = _bucket.Nested(Key.Metadata).GetDataModelValue(_referenceTracker, _list.GetMetadata()).AsListOrDefault();

		if (metadata != _list.GetMetadata())
		{
			_list.SetMetadataInternal(metadata, throwOnDeny: false);
		}

		for (var index = 0; index < _storedCount; index++)
		{
			var entryBucket = _bucket.Nested(index);

			_list.TryGet(index, out var baseEntry);

			entryBucket.TryGet(Key.Access, out DataModelAccess access);
			var key = entryBucket.GetString(Key.Key);
			var value = entryBucket.GetDataModelValue(_referenceTracker, baseEntry.Value);
			var entryMetadata = entryBucket.Nested(Key.Metadata).GetDataModelValue(_referenceTracker, baseEntry.Metadata).AsListOrDefault();

			_list.SetInternal(index, key, value, access, entryMetadata, throwOnDeny: false);
		}

		_list.SetLengthInternal(_storedCount, throwOnDeny: false);
	}

	private void ClearWritableEntries()
	{
		if (_list.Access != DataModelAccess.Writable)
		{
			return;
		}

		if (!_list.HasItemAccess)
		{
			_list.SetLengthInternal(length: 0, throwOnDeny: false);

			return;
		}

		foreach (var entry in _list.Entries)
		{
			if (entry.Access == DataModelAccess.Writable)
			{
				_list.SetInternal(entry.Index, key: null, value: default, DataModelAccess.Writable, metadata: null, throwOnDeny: false);
			}
		}
	}

	/// <summary>The list is stored for the first time: the objects it holds get the references of this list.</summary>
	private void StoreList()
	{
		if (_list.Access != DataModelAccess.Writable)
		{
			_bucket.Add(Key.Access, _list.Access);
		}

		if (_list.CaseInsensitive)
		{
			_bucket.Add(Key.CaseInsensitive, value: true);
		}

		var metadata = new DataModelList.Entry(_list.GetMetadata());
		StoreMetadata(metadata, replace: false);
		AddReferences(metadata);

		foreach (var entry in _list.Entries)
		{
			StoreEntry(entry.Index, entry);
			AddReferences(entry);
		}

		if (_list.Count > 0 || metadata.Metadata is not null)
		{
			StoreCount(_list.Count);
		}
	}

	private void OnChange(DataModelList.ChangeAction action, in DataModelList.Entry entry)
	{
		switch (action)
		{
			// Raised before the entry is replaced.
			case DataModelList.ChangeAction.Reset:
				RemoveReferences(entry);

				break;

			// Raised after the entry is set: the count may have grown.
			case DataModelList.ChangeAction.Append:
			case DataModelList.ChangeAction.SetCsKey:
			case DataModelList.ChangeAction.SetCiKey:
			case DataModelList.ChangeAction.SetAt:
				StoreEntry(entry.Index, entry);
				AddReferences(entry);
				StoreCount(_list.Count);

				break;

			// Raised after the entries from the index on are moved one up.
			case DataModelList.ChangeAction.InsertAt:
				for (var index = entry.Index; index < _list.Count; index++)
				{
					_list.TryGet(index, out var moved);
					StoreEntry(index, moved);
				}

				AddReferences(entry);
				StoreCount(_list.Count);

				break;

			// Raised before the entry is removed: the entries after it are moved one down.
			case DataModelList.ChangeAction.RemoveAt:
			{
				RemoveReferences(entry);

				var last = _list.Count - 1;

				for (var index = entry.Index; index < last; index++)
				{
					_list.TryGet(index + 1, out var moved);
					StoreEntry(index, moved);
				}

				_bucket.Nested(last).RemoveSubtree(Bucket.RootKey);
				StoreCount(last);

				break;
			}

			// Raised before the count is set: the entry carries the new count in its index.
			case DataModelList.ChangeAction.SetCount:
				foreach (var item in _list.Entries)
				{
					if (item.Index >= entry.Index)
					{
						RemoveReferences(item);
						_bucket.Nested(item.Index).RemoveSubtree(Bucket.RootKey);
					}
				}

				StoreCount(entry.Index);

				break;

			// Raised before the metadata is set.
			case DataModelList.ChangeAction.SetMetadata:
				RemoveReferences(new DataModelList.Entry(_list.GetMetadata()));
				StoreMetadata(entry, replace: _list.GetMetadata() is not null);
				AddReferences(entry);
				StoreCount(_list.Count);

				break;

			default:
				throw Infra.Unmatched(action);
		}
	}

	private void StoreCount(int count)
	{
		if (!_countStored || count != _storedCount)
		{
			_bucket.Add(Key.Count, count);
			_storedCount = count;
			_countStored = true;
		}
	}

	private void StoreMetadata(in DataModelList.Entry entry, bool replace)
	{
		var metadataBucket = _bucket.Nested(Key.Metadata);

		if (replace)
		{
			metadataBucket.RemoveSubtree(Bucket.RootKey);
		}

		if (entry.Metadata is not null)
		{
			metadataBucket.SetDataModelValue(_referenceTracker, entry.Metadata);
		}
	}

	/// <summary>
	///     Writes the entry under the index, in place of what was stored there (an index from the stored count on has
	///     nothing): an empty entry leaves no keys.
	/// </summary>
	private void StoreEntry(int index, in DataModelList.Entry entry)
	{
		var entryBucket = _bucket.Nested(index);

		if (index < _storedCount)
		{
			entryBucket.RemoveSubtree(Bucket.RootKey);
		}

		if (entry.Key is not null)
		{
			entryBucket.Add(Key.Key, entry.Key);
		}

		if (entry.Access != DataModelAccess.Writable)
		{
			entryBucket.Add(Key.Access, entry.Access);
		}

		if (entry.Metadata is not null)
		{
			entryBucket.Nested(Key.Metadata).SetDataModelValue(_referenceTracker, entry.Metadata);
		}

		entryBucket.SetDataModelValue(_referenceTracker, entry.Value);
	}

	private void AddReferences(in DataModelList.Entry entry)
	{
		_referenceTracker.AddReference(entry.Value);
		_referenceTracker.AddReference(entry.Metadata);
	}

	private void RemoveReferences(in DataModelList.Entry entry)
	{
		_referenceTracker.RemoveReference(entry.Value);
		_referenceTracker.RemoveReference(entry.Metadata);
	}

	public override void Dispose()
	{
		_list.Change -= OnChange;

		base.Dispose();
	}
}
