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

namespace Xtate.Persistence.Services;

internal sealed class OrderedSetPersistingController<T> : IDisposable where T : class, IDocumentId
{
	private const int DocumentId = 0;

	private const int Operation = 1;

	private const int Added = 2;

	private const int Deleted = 3;

	private const int Item = 4;

	private readonly Bucket _bucket;

	private readonly OrderedSet<T> _orderedSet;

	private readonly Action<Bucket, T>? _storeItemAction;

	private int _record;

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

		var shrink = !orderedSet.IsEmpty;

		// The state of an item (for an invoke: its invoke id) is restored from its last Added record, and only for an item that
		// is still in the set at the end: an item that was deleted later keeps no state of the record that added it.
		var restored = restoreItemAction is not null ? new Dictionary<T, Bucket>() : null;

		while (true)
		{
			var recordBucket = bucket.Nested(_record);

			if (!recordBucket.TryGet(Operation, out int operation) ||
				!recordBucket.TryGet(DocumentId, out int documentId))
			{
				break;
			}

			if (operation is Added or Deleted)
			{
				var result = entityMap.TryGetEntityByDocumentId(documentId, out var entity);
				Infra.Assert(result);
				var item = entity.UseAncestor.As<T>();

				if (operation == Added)
				{
					if (restored is not null)
					{
						restored[item] = recordBucket.Nested(Item);
					}

					orderedSet.Add(item);
				}
				else
				{
					orderedSet.Delete(item);
					restored?.Remove(item);
					shrink = true;
				}
			}

			_record++;
		}

		if (restored is not null)
		{
			foreach (var (item, itemBucket) in restored)
			{
				restoreItemAction!(itemBucket, item);
			}
		}

		if (shrink)
		{
			bucket.RemoveSubtree(Bucket.RootKey);

			_record = 0;

			foreach (var entity in orderedSet)
			{
				var recordBucket = bucket.Nested(_record++);
				recordBucket.Add(DocumentId, entity.UseAncestor.As<IDocumentId>().DocumentId);
				_storeItemAction?.Invoke(recordBucket.Nested(Item), entity);
				recordBucket.Add(Operation, Added);
			}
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
			{
				Infra.NotNull(item);

				var bucket = _bucket.Nested(_record++);
				bucket.Add(DocumentId, item.UseAncestor.As<IDocumentId>().DocumentId);
				_storeItemAction?.Invoke(bucket.Nested(Item), item);
				bucket.Add(Operation, Added);

				break;
			}

			case OrderedSet<T>.ChangedAction.Clear:
				_record = 0;
				_bucket.RemoveSubtree(Bucket.RootKey);

				break;

			case OrderedSet<T>.ChangedAction.Delete:
				if (_orderedSet.IsEmpty)
				{
					_record = 0;
					_bucket.RemoveSubtree(Bucket.RootKey);
				}
				else
				{
					var bucket = _bucket.Nested(_record++);
					bucket.Add(DocumentId, item!.UseAncestor.As<IDocumentId>().DocumentId);
					bucket.Add(Operation, Deleted);
				}

				break;

			default:
				throw Infra.Unmatched(action);
		}
	}
}
