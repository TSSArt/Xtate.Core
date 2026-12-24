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

using Xtate.Ancestor.Extensions;
using Xtate.Interpreter;
using Xtate.Interpreter.Internal;
using Xtate.Persistence.Internal;

namespace Xtate.Persistence.Services;

/// <summary>
///     Keeps an ordered set in its bucket as it is now: its count and every item under its position, so the bucket holds
///     as many keys as the set has items, whatever number of changes it had.
/// </summary>
internal sealed class OrderedSetPersistingController<T> : IDisposable where T : class, IDocumentId
{
	private const int DocumentId = 0;

	private const int Item = 1;

	private readonly Bucket _bucket;

	/// <summary>The items in the order they are stored: a deleted item is gone from the set when it says so.</summary>
	private readonly List<T> _items = [];

	private readonly OrderedSet<T> _orderedSet;

	private readonly Action<Bucket, T>? _storeItemAction;

	public OrderedSetPersistingController(in Bucket bucket, OrderedSet<T> orderedSet, IEntityMap entityMap) : this(bucket, orderedSet, entityMap, storeItemAction: null, restoreItemAction: null) { }

	public OrderedSetPersistingController(in Bucket bucket,
										  OrderedSet<T> orderedSet,
										  IEntityMap entityMap,
										  Action<Bucket, T>? storeItemAction,
										  Action<Bucket, T>? restoreItemAction)
	{
		_bucket = bucket;
		_orderedSet = orderedSet;
		_storeItemAction = storeItemAction;

		var prefilled = !orderedSet.IsEmpty;

		bucket.TryGet(Key.Count, out int count);

		for (var position = 0; position < count; position++)
		{
			var itemBucket = bucket.Nested(position);
			itemBucket.TryGet(DocumentId, out int documentId);

			var result = entityMap.TryGetEntityByDocumentId(documentId, out var entity);
			Infra.Assert(result);

			orderedSet.Add(entity.UseAncestor.As<T>());
		}

		if (restoreItemAction is not null)
		{
			for (var position = 0; position < count; position++)
			{
				restoreItemAction(bucket.Nested(position).Nested(Item), orderedSet[orderedSet.Count - count + position]);
			}
		}

		_items.AddRange(orderedSet);

		if (prefilled)
		{
			bucket.RemoveSubtree(Bucket.RootKey);

			for (var position = 0; position < _items.Count; position++)
			{
				StoreItem(position, replace: false);
			}

			bucket.Add(Key.Count, _items.Count);
		}

		orderedSet.Changed += OnChanged;
	}

#region Interface IDisposable

	public void Dispose()
	{
		_orderedSet.Changed -= OnChanged;
	}

#endregion

	private void OnChanged(OrderedSet<T>.ChangedAction action, T? item)
	{
		switch (action)
		{
			case OrderedSet<T>.ChangedAction.Add:
				Infra.NotNull(item);

				_items.Add(item);
				StoreItem(_items.Count - 1, replace: false);
				_bucket.Add(Key.Count, _items.Count);

				break;

			case OrderedSet<T>.ChangedAction.Clear:
				_items.Clear();
				_bucket.RemoveSubtree(Bucket.RootKey);

				break;

			// Raised after the item is deleted: the items after it are moved one down.
			case OrderedSet<T>.ChangedAction.Delete:
			{
				Infra.NotNull(item);

				var deleted = _items.IndexOf(item);

				if (deleted < 0)
				{
					break;
				}

				_items.RemoveAt(deleted);

				if (_items.Count == 0)
				{
					_bucket.RemoveSubtree(Bucket.RootKey);

					break;
				}

				for (var position = deleted; position < _items.Count; position++)
				{
					StoreItem(position, replace: true);
				}

				_bucket.Nested(_items.Count).RemoveSubtree(Bucket.RootKey);
				_bucket.Add(Key.Count, _items.Count);

				break;
			}

			default:
				throw Infra.Unmatched(action);
		}
	}

	private void StoreItem(int position, bool replace)
	{
		var itemBucket = _bucket.Nested(position);

		if (replace)
		{
			itemBucket.RemoveSubtree(Bucket.RootKey);
		}

		var item = _items[position];
		itemBucket.Add(DocumentId, item.UseAncestor.As<IDocumentId>().DocumentId);
		_storeItemAction?.Invoke(itemBucket.Nested(Item), item);
	}
}
