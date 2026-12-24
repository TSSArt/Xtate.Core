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

using System.Buffers;
using Xtate.Persistence.Internal;

namespace Xtate.Persistence.Services;

public class InMemoryStorage : IStorage
{
	private readonly SortedSet<Entry>? _readModel;

	private IMemoryOwner<byte>? _baselineOwner;

	private Memory<byte> _buffer;

	/// <summary>
	///     The blocks that are full: each with the part of it that was in the transaction log when it was filled. The log
	///     begins after the <see cref="_committedBuffers" />.
	/// </summary>
	private List<(IMemoryOwner<byte> Owner, Memory<byte> Log)>? _buffers;

	/// <summary>
	///     How many of the full blocks, counted from the first, have nothing in the transaction log: a check point does not
	///     look at them, so what it costs does not grow with the storage.
	/// </summary>
	private int _committedBuffers;

	/// <summary>The size of the current data as <see cref="WriteDataToSpan" /> writes it.</summary>
	private int _dataSize;

	private bool _disposed;

	/// <summary>Where the transaction log starts in the block that is written now: before it the block holds committed data.</summary>
	private int _logStart;

	private IMemoryOwner<byte>? _owner;

	public InMemoryStorage(ReadOnlySpan<byte> baseline) : this(false)
	{
		if (!baseline.IsEmpty)
		{
			InitFromBaseline(baseline);
		}
	}

	public InMemoryStorage(bool writeOnly = true)
	{
		if (!writeOnly)
		{
			_readModel = CreateReadModel();
		}
	}

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IStorage

	public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
	{
		if (key.IsEmpty) throw new ArgumentException(Resources.Exception_KeyShouldNotBeEmpty, nameof(key));

		Write(key, value);
	}

	public void Remove(ReadOnlySpan<byte> key)
	{
		if (key.IsEmpty) throw new ArgumentException(Resources.Exception_KeyShouldNotBeEmpty, nameof(key));

		Write(key, []);
	}

	public void RemoveAll(ReadOnlySpan<byte> prefix) => Write([], prefix);

	public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key)
	{
		if (_readModel is null)
		{
			throw new InvalidOperationException(Resources.Exception_StorageNotAvailableForReadOperations);
		}

		var buffer = AllocateBuffer(key.Length, share: true);
		key.CopyTo(buffer.Span);

		return _readModel.TryGetValue(new Entry(buffer), out var result) ? result.Value : ReadOnlyMemory<byte>.Empty;
	}

#endregion

	private static IMemoryOwner<byte> Rent(int size = -1) => MemoryPool<byte>.Shared.Rent(size);

	private void InitFromBaseline(ReadOnlySpan<byte> baseline)
	{
		_baselineOwner = Rent(baseline.Length);
		var memory = _baselineOwner.Memory[..baseline.Length];
		baseline.CopyTo(memory.Span);

		try
		{
			while (!baseline.IsEmpty)
			{
				var keyLengthLength = Encode.GetLength(baseline[0]);
				var keyLength = Encode.Decode(baseline[..keyLengthLength]);
				var key = memory.Slice(keyLengthLength, keyLength);

				// A key without the length of its value.
				if (keyLengthLength + keyLength == baseline.Length)
				{
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
				}

				var valueLengthLength = Encode.GetLength(baseline[keyLengthLength + keyLength]);
				var valueLength = Encode.Decode(baseline.Slice(keyLengthLength + keyLength, valueLengthLength));
				var value = memory.Slice(keyLengthLength + keyLength + valueLengthLength, valueLength);

				AddToReadModel(key, value);

				var rowSize = keyLengthLength + keyLength + valueLengthLength + valueLength;
				baseline = baseline[rowSize..];
				memory = memory[rowSize..];
			}
		}
		catch (ArgumentException ex)
		{
			// Encode says so of a number that is not encoded, and a slice of a length beyond the data: the data is not a
			// storage. Nothing else is done here that could throw it.
			_baselineOwner.Dispose();

			throw new PersistenceException(Resources.Exception_IncorrectDataFormat, ex);
		}
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing && !_disposed)
		{
			TruncateLog(true);

			_baselineOwner?.Dispose();

			_disposed = true;
		}
	}

	private void Write(in ReadOnlySpan<byte> key, in ReadOnlySpan<byte> value)
	{
		var keyLengthLength = Encode.GetEncodedLength(key.Length);
		var valueLengthLength = Encode.GetEncodedLength(value.Length);

		var memory = AllocateBuffer(key.Length + value.Length + keyLengthLength + valueLengthLength);

		var keyLenMemory = memory[..keyLengthLength];
		var keyMemory = memory.Slice(keyLengthLength, key.Length);
		var valueLenMemory = memory.Slice(keyLengthLength + key.Length, valueLengthLength);
		var valueMemory = memory.Slice(keyLengthLength + key.Length + valueLengthLength, value.Length);

		Encode.WriteEncodedValue(keyLenMemory.Span, key.Length);
		key.CopyTo(keyMemory.Span);
		Encode.WriteEncodedValue(valueLenMemory.Span, value.Length);
		value.CopyTo(valueMemory.Span);

		AddToReadModel(keyMemory, valueMemory);
	}

	private static SortedSet<Entry> CreateReadModel() => [];

	private void AddToReadModel(in Memory<byte> key, in Memory<byte> value)
	{
		if (_readModel is null)
		{
			return;
		}

		if (key.IsEmpty)
		{
			if (value.IsEmpty)
			{
				_readModel.Clear();
				_dataSize = 0;
			}
			else
			{
				while (RemoveFromReadModel(Entry.AnyWithPrefix(value))) { }
			}
		}
		else
		{
			RemoveFromReadModel(new Entry(key));

			if (!value.IsEmpty)
			{
				_readModel.Add(new Entry(key, value));
				_dataSize += GetRowSize(key.Length, value.Length);
			}
		}
	}

	private bool RemoveFromReadModel(in Entry search)
	{
		if (!_readModel!.TryGetValue(search, out var entry))
		{
			return false;
		}

		_readModel.Remove(entry);
		_dataSize -= GetRowSize(entry.Key.Length, entry.Value.Length);

		return true;
	}

	private static int GetRowSize(int keyLength, int valueLength) => Encode.GetEncodedLength(keyLength) + keyLength + Encode.GetEncodedLength(valueLength) + valueLength;

	private Memory<byte> AllocateBuffer(int size, bool share = false)
	{
		if (_buffer.Length < size)
		{
			if (_owner is not null)
			{
				_buffers ??= [];

				_buffers.Add((_owner, _owner.Memory[_logStart..^_buffer.Length]));
			}

			_logStart = 0;

			_owner = Rent();

			if (_owner.Memory.Length < size)
			{
				_owner.Dispose();
				_owner = Rent(size);
			}

			_buffer = _owner.Memory;
		}

		var result = _buffer[..size];

		if (!share)
		{
			_buffer = _buffer[size..];
		}

		return result;
	}

	public int GetTransactionLogSize()
	{
		var size = _owner is not null ? _owner.Memory.Length - _buffer.Length - _logStart : 0;

		if (_buffers is not null)
		{
			for (var i = _committedBuffers; i < _buffers.Count; i++)
			{
				size += _buffers[i].Log.Length;
			}
		}

		return size;
	}

	public void WriteTransactionLogToSpan(Span<byte> span, bool truncateLog = true)
	{
		if (_buffers is not null)
		{
			for (var i = _committedBuffers; i < _buffers.Count; i++)
			{
				var log = _buffers[i].Log;
				log.Span.CopyTo(span);
				span = span[log.Length..];
			}
		}

		if (_owner is not null)
		{
			_owner.Memory[_logStart..^_buffer.Length].Span.CopyTo(span);
		}

		if (truncateLog)
		{
			TruncateLog(false);
		}
	}

	/// <summary>Drops the transaction log once it is written: the changes in it are durable.</summary>
	public void TruncateTransactionLog() => TruncateLog(false);

	public int GetDataSize()
	{
		if (_readModel is null)
		{
			throw new InvalidOperationException(Resources.Exception_StorageNotAvailableForReadOperations);
		}

		return _dataSize;
	}

	public void WriteDataToSpan(Span<byte> span)
	{
		if (_readModel is null)
		{
			throw new InvalidOperationException(Resources.Exception_StorageNotAvailableForReadOperations);
		}

		foreach (var (key, value) in _readModel)
		{
			var keyLengthLength = Encode.GetEncodedLength(key.Length);
			var keyLenSpan = span[..keyLengthLength];
			var keySpan = span.Slice(keyLengthLength, key.Length);

			Encode.WriteEncodedValue(keyLenSpan, key.Length);
			key.Span.CopyTo(keySpan);

			var valueLengthLength = Encode.GetEncodedLength(value.Length);
			var valueLenSpan = span.Slice(keyLengthLength + key.Length, valueLengthLength);
			var valueSpan = span.Slice(keyLengthLength + key.Length + valueLengthLength, value.Length);

			Encode.WriteEncodedValue(valueLenSpan, value.Length);
			value.Span.CopyTo(valueSpan);

			span = span[(keyLengthLength + key.Length + valueLengthLength + value.Length)..];
		}
	}

	private void TruncateLog(bool forceDispose)
	{
		if (_readModel is null || forceDispose)
		{
			if (_buffers is not null)
			{
				foreach (var (owner, _) in _buffers)
				{
					owner.Dispose();
				}
			}

			_owner?.Dispose();
			_owner = null;

			_buffers = null;
			_committedBuffers = 0;

			_buffer = Memory<byte>.Empty;
			_logStart = 0;
		}
		else
		{
			// The read model refers to the committed data in the blocks: they stay. The rest of the block that is written now
			// takes the next changes.
			if (_buffers is not null)
			{
				_committedBuffers = _buffers.Count;
			}

			if (_owner is not null)
			{
				_logStart = _owner.Memory.Length - _buffer.Length;
			}
		}
	}

	private readonly struct Entry(ReadOnlyMemory<byte> key, ReadOnlyMemory<byte> value = default) : IComparable<Entry>
	{
		public readonly ReadOnlyMemory<byte> Key = key;

		public readonly ReadOnlyMemory<byte> Value = value;

		private readonly bool _isPrefix;

		private Entry(ReadOnlyMemory<byte> key, bool isPrefix) : this(key) => _isPrefix = isPrefix;

	#region Interface IComparable<Entry>

		public int CompareTo(Entry other)
		{
			if (Key.IsEmpty)
			{
				return other.Key.IsEmpty ? 0 : 1;
			}

			if (other.Key.IsEmpty)
			{
				return -1;
			}

			var key = Key.Span;
			var otherKey = other.Key.Span;

			if ((_isPrefix && otherKey.StartsWith(key)) || (other._isPrefix && key.StartsWith(otherKey)))
			{
				return 0;
			}

			return key.SequenceCompareTo(otherKey);
		}

	#endregion

		/// <summary>
		///     A value to search the read model with: it is equal to every entry whose key starts with
		///     <paramref name="prefix" />. Such keys stand next to each other in the order, so the order stays valid.
		/// </summary>
		public static Entry AnyWithPrefix(ReadOnlyMemory<byte> prefix) => new(prefix, isPrefix: true);

		public void Deconstruct(out ReadOnlyMemory<byte> key, out ReadOnlyMemory<byte> value)
		{
			key = Key;
			value = Value;
		}
	}
}
