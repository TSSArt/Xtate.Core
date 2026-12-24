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

using System.Threading.Channels;

namespace Xtate.Persistence.Services;

/// <summary>
///     A channel whose items stay in the storage until their owner has dealt with them durably. An item is stored before
///     its write returns, and reading it changes nothing in the storage: it only moves <see cref="LastRead" />. The owner
///     keeps that number with its own state and passes it to <see cref="Consumed" />, also to a channel opened over the
///     storage again. The cells of consumed items are removed with the next item stored, so consuming writes nothing.
/// </summary>
public class PersistedChannel<T> : Channel<T> where T : class
{
	/// <summary>
	///     How many cells are removed before the storage is shrunk. A shrink rewrites the storage: it is not done for every
	///     item, also when the storage holds little else than the last one.
	/// </summary>
	private const int RemovedCellsToShrink = 64;

	/// <summary>Stands in <see cref="_completed" /> for a channel that was completed without an error.</summary>
	[SuppressMessage(category: "ReSharper", checkId: "StaticMemberInGenericType")]
	private static readonly Exception CompletedWithoutError = new();

	private readonly Bucket _bucket;

	private readonly TaskCompletionSource _completion;

	private readonly Func<Bucket, T> _restore;

	private readonly ITransactionalStorage _storage;

	/// <summary>Only one item is written to the storage at a time; the bucket is read and written under this lock.</summary>
	private readonly SemaphoreSlim _storageLock = new(initialCount: 1, maxCount: 1);

	private readonly Action<Bucket, T> _store;

	/// <summary>
	///     Items stored by this channel and not read yet: the cells from <see cref="_writtenStart" /> to the tail. Its lock
	///     guards the numbers, these items and the waiting reader; nothing waits for the storage under it.
	/// </summary>
	private readonly Queue<T> _written = new();

	private Exception? _completed;

	private int _consumed;

	/// <summary>The cells up to this number are removed from the bucket.</summary>
	private int _headIndex;

	private int _lastRead;

	/// <summary>
	///     The cells removed since the storage was asked to shrink; written under <see cref="_storageLock" />. What was
	///     removed before the channel was opened is not known: the storage is asked with the first item.
	/// </summary>
	private int _removedCells = RemovedCellsToShrink;

	/// <summary>The item of the cell after <see cref="_lastRead" />, read from the storage.</summary>
	private T? _restored;

	private int _storing;

	private int _tailIndex;

	private TaskCompletionSource? _waiter;

	private int _writtenStart;

	public PersistedChannel(ITransactionalStorage storage, Action<Bucket, T> store, Func<Bucket, T> restore)
	{
		_storage = storage;
		_store = store;
		_restore = restore;

		_bucket = new Bucket(storage);
		_headIndex = _bucket.TryGet(Keys.Head, out int head) ? head : 0;
		_tailIndex = _bucket.TryGet(Keys.Tail, out int tail) ? tail : 0;
		_consumed = _lastRead = _headIndex;
		_writtenStart = unchecked(_tailIndex + 1);

		_completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		Reader = new ChannelReader(this);
		Writer = new ChannelWriter(this);
	}

	/// <summary>The number of the item read last. Items are numbered from one in the order they were written.</summary>
	public int LastRead
	{
		get
		{
			lock (_written)
			{
				return _lastRead;
			}
		}
	}

	private int Count
	{
		get
		{
			lock (_written)
			{
				return unchecked(_tailIndex - _lastRead);
			}
		}
	}

	private bool HasNextInMemory => _restored is not null || (_written.Count > 0 && _writtenStart == unchecked(_lastRead + 1));

	/// <summary>
	///     The owner has dealt durably with the items up to <paramref name="number" />. They are not read again: a channel
	///     opened over the storage again skips them once its owner passes the same number. Their cells are removed with the
	///     next item stored.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException">The number is beyond the last item stored.</exception>
	public void Consumed(int number)
	{
		lock (_written)
		{
			if (unchecked(number - _tailIndex) > 0)
			{
				throw new ArgumentOutOfRangeException(nameof(number));
			}

			if (unchecked(number - _lastRead) > 0)
			{
				_restored = null;

				while (_written.Count > 0 && unchecked(number - _writtenStart) >= 0)
				{
					_written.Dequeue();
					_writtenStart = unchecked(_writtenStart + 1);
				}

				_lastRead = number;

				CheckCompletedAndDrained(throwIfError: false);
			}

			if (unchecked(number - _consumed) > 0)
			{
				_consumed = number;
			}
		}
	}

	/// <summary>
	///     Gives back the space of the removed cells once there are enough of them. A failure loses no item: the storage
	///     goes on as it is, and is asked again after as many removed cells.
	/// </summary>
	public async ValueTask Shrink()
	{
		// Without the lock: a writer whose item is stored does not wait for the items of the others.
		if (Volatile.Read(ref _removedCells) < RemovedCellsToShrink)
		{
			return;
		}

		await _storageLock.WaitAsync().ConfigureAwait(false);

		try
		{
			if (_removedCells >= RemovedCellsToShrink)
			{
				_removedCells = 0;

				await _storage.Shrink().ConfigureAwait(false);
			}
		}
		finally
		{
			_storageLock.Release();
		}
	}

	private bool TryRead([MaybeNullWhen(false)] out T item)
	{
		lock (_written)
		{
			if (_restored is not null)
			{
				item = _restored;
				_restored = null;
			}
			else if (_written.Count > 0 && _writtenStart == unchecked(_lastRead + 1))
			{
				item = _written.Dequeue();
				_writtenStart = unchecked(_writtenStart + 1);
			}
			else
			{
				item = null;

				return false;
			}

			_lastRead = unchecked(_lastRead + 1);

			CheckCompletedAndDrained(throwIfError: false);

			return true;
		}
	}

	private async ValueTask<bool> WaitToReadAsync(CancellationToken token)
	{
		while (true)
		{
			Task? waiting;

			lock (_written)
			{
				if (HasNextInMemory)
				{
					return true;
				}

				if (_tailIndex != _lastRead)
				{
					waiting = null;
				}
				else if (CheckCompletedAndDrained())
				{
					return false;
				}
				else
				{
					waiting = (_waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
				}
			}

			if (waiting is null)
			{
				await RestoreNext(token).ConfigureAwait(false);
			}
			else
			{
				await waiting.WaitAsync(token).ConfigureAwait(false);
			}
		}
	}

	/// <summary>Reads the next item from the storage: it was stored before this channel was opened.</summary>
	private async ValueTask RestoreNext(CancellationToken token)
	{
		await _storageLock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			int next;

			lock (_written)
			{
				if (HasNextInMemory || _tailIndex == _lastRead)
				{
					return;
				}

				next = unchecked(_lastRead + 1);
			}

			var item = _restore(_bucket.Nested(next));

			lock (_written)
			{
				if (_restored is null && unchecked(_lastRead + 1) == next)
				{
					_restored = item;
				}
			}
		}
		finally
		{
			_storageLock.Release();
		}
	}

	private ValueTask<bool> WaitToWriteAsync(CancellationToken token)
	{
		token.ThrowIfCancellationRequested();

		lock (_written)
		{
			return new ValueTask<bool>(_completed is null);
		}
	}

	/// <summary>An item is accepted only once it is stored, which cannot be done synchronously.</summary>
	private bool TryWrite()
	{
		lock (_written)
		{
			return _completed is null ? false : throw new ChannelClosedException();
		}
	}

	private async ValueTask WriteAsync(T item, CancellationToken token)
	{
		Infra.NotNull(item);

		lock (_written)
		{
			if (_completed is not null)
			{
				throw new ChannelClosedException();
			}

			_storing++;
		}

		try
		{
			await Store(item, token).ConfigureAwait(false);
		}
		finally
		{
			TaskCompletionSource? waiter;

			lock (_written)
			{
				_storing--;

				waiter = _waiter;
				_waiter = null;

				CheckCompletedAndDrained(throwIfError: false);
			}

			waiter?.TrySetResult();
		}
	}

	private async ValueTask Store(T item, CancellationToken token)
	{
		await _storageLock.WaitAsync(token).ConfigureAwait(false);

		try
		{
			RemoveConsumedCells();

			var cellIndex = unchecked(_tailIndex + 1);

			try
			{
				_store(_bucket.Nested(cellIndex), item);
				_bucket.Add(Keys.Tail, cellIndex);

				await _storage.CheckPoint(0).ConfigureAwait(false);
			}
			catch
			{
				// A part of the cell may be written: nothing of it may stay for the next item in the same cell.
				_bucket.Add(Keys.Tail, _tailIndex);
				_bucket.RemoveSubtree(cellIndex);

				throw;
			}

			lock (_written)
			{
				if (_written.Count == 0)
				{
					_writtenStart = cellIndex;
				}

				_written.Enqueue(item);
				_tailIndex = cellIndex;
			}
		}
		finally
		{
			_storageLock.Release();
		}
	}

	/// <summary>Removes the cells of the consumed items; the removal is written with the item stored next.</summary>
	private void RemoveConsumedCells()
	{
		int consumed;

		lock (_written)
		{
			consumed = _consumed;
		}

		if (unchecked(consumed - _headIndex) <= 0)
		{
			return;
		}

		for (var cellIndex = unchecked(_headIndex + 1); cellIndex != unchecked(consumed + 1); cellIndex = unchecked(cellIndex + 1))
		{
			_bucket.RemoveSubtree(cellIndex);
		}

		_bucket.Add(Keys.Head, consumed);
		_removedCells += unchecked(consumed - _headIndex);
		_headIndex = consumed;
	}

	private bool TryComplete(Exception? error)
	{
		TaskCompletionSource? waiter;

		lock (_written)
		{
			if (_completed is not null)
			{
				return false;
			}

			_completed = error ?? CompletedWithoutError;

			waiter = _waiter;
			_waiter = null;

			CheckCompletedAndDrained(throwIfError: false);
		}

		waiter?.TrySetResult();

		return true;
	}

	/// <summary>Whether the channel is completed and every item is read; called under the lock of <see cref="_written" />.</summary>
	private bool CheckCompletedAndDrained(bool throwIfError = true)
	{
		if (_completed is null || _tailIndex != _lastRead || _storing > 0)
		{
			return false;
		}

		if (_completed == CompletedWithoutError)
		{
			_completion.TrySetResult();

			return true;
		}

		if (_completed is OperationCanceledException ex)
		{
			_completion.TrySetCanceled(ex.CancellationToken);
		}
		else
		{
			_completion.TrySetException(_completed);
		}

		return !throwIfError ? true : throw _completed;
	}

	private enum Keys
	{
		Head,

		Tail
	}

	private class ChannelReader(PersistedChannel<T> persistentChannel) : ChannelReader<T>
	{
		public override bool CanCount => true;

		public override Task Completion => persistentChannel._completion.Task;

		public override int Count => persistentChannel.Count;

		public override bool TryRead([MaybeNullWhen(false)] out T item) => persistentChannel.TryRead(out item);

		public override ValueTask<bool> WaitToReadAsync(CancellationToken token = default) => persistentChannel.WaitToReadAsync(token);
	}

	private class ChannelWriter(PersistedChannel<T> persistentChannel) : ChannelWriter<T>
	{
		public override bool TryWrite(T item)
		{
			Infra.NotNull(item);

			return persistentChannel.TryWrite();
		}

		public override bool TryComplete(Exception? error = null) => persistentChannel.TryComplete(error);

		public override ValueTask WriteAsync(T item, CancellationToken token = default) => persistentChannel.WriteAsync(item, token);

		public override ValueTask<bool> WaitToWriteAsync(CancellationToken token = default) => persistentChannel.WaitToWriteAsync(token);
	}
}
