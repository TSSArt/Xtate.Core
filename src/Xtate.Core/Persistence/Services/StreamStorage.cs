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
using System.IO;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence.Internal;

namespace Xtate.Persistence.Services;

public class StreamStorage : ITransactionalStorage, IAsyncInitialization
{
	private const byte SkipMark = 0;

	private const int SkipBlockMark = 2;

	private const byte FinalMark = 4;

	private const int StorageCutEventId = 15211;

	private const int FailedCheckPointCutEventId = 15212;

	private const int ShrunkEventId = 15213;

	private const int FinalMarkLength = 1;

	private static readonly int MaxInt32Length = Encode.GetEncodedLength(int.MaxValue);

	/// <summary>The longest stream that is read into one array (<c>Array.MaxLength</c>) with the room the reading needs.</summary>
	private static readonly int MaxStreamLength = 0x7FFF_FFC7 - 8 * MaxInt32Length;

	private readonly bool _disposeStream;

	private readonly DisposingToken _disposingToken = new();

	private readonly int _rollbackLevel;

	private readonly Stream _stream;

	private bool _canShrink = true;

	/// <summary>
	///     The length of the stream up to its last check point that was written completely: a check point that failed
	///     leaves a part of it behind, which the next one cuts off. Unknown while a shrink is not done, and after one that
	///     failed: the next check point reads the stream to find it.
	/// </summary>
	private long? _committedEnd;

	private bool _disposed;

	/// <summary>
	///     The last check point has level 0 and was written by this object: without changes after it, the state in memory is
	///     the state a shrink has to write. Not known of a stream that was only read, and of one whose shrink failed.
	/// </summary>
	private bool _endsWithLevelZero;

	private InMemoryStorage _inMemoryStorage = null!;

	public StreamStorage(Stream stream, bool disposeStream = true, int? rollbackLevel = null)
	{
		Infra.Requires(stream);

		_stream = stream;
		_disposeStream = disposeStream;
		_rollbackLevel = rollbackLevel ?? int.MaxValue;

		if (!stream.CanRead || !stream.CanWrite || !stream.CanSeek)
		{
			throw new ArgumentException(Resources.Exception_StreamShouldSupportReadWriteSeekOperations, nameof(stream));
		}
	}

	public required Func<bool, InMemoryStorage> InMemoryStorageFactory { private get; [SetByIoC] init; }

	public required Func<ReadOnlyMemory<byte>, InMemoryStorage> InMemoryStorageBaselineFactory { private get; [SetByIoC] init; }

	public required ILogger<StreamStorage> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IAsyncInitialization

	public virtual async ValueTask InitializeAsync()
	{
		if (_inMemoryStorage is null)
		{
			_inMemoryStorage = await ReadStream(_rollbackLevel).ConfigureAwait(false);
			_committedEnd = _stream.Length;
		}
	}

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IStorage

	/// <remarks>The memory is valid until the next <see cref="Shrink" />, which gives it back: read it before.</remarks>
	public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => _inMemoryStorage.Get(key);

	public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _inMemoryStorage.Set(key, value);

	public void Remove(ReadOnlySpan<byte> key) => _inMemoryStorage.Remove(key);

	public void RemoveAll(ReadOnlySpan<byte> prefix) => _inMemoryStorage.RemoveAll(prefix);

#endregion

#region Interface ITransactionalStorage

	public async ValueTask CheckPoint(int level)
	{
		Infra.RequiresNonNegative(level);

		var transactionLogSize = _inMemoryStorage.GetTransactionLogSize();

		if (transactionLogSize == 0)
		{
			return;
		}

		if (level == 0)
		{
			_canShrink = true;
		}

		var buf = ArrayPool<byte>.Shared.Rent(transactionLogSize + 2 * MaxInt32Length);

		try
		{
			var mark = (level << 1) + 1;
			var markSizeLength = GetMarkSizeLength(mark, transactionLogSize);
			WriteMarkSize(buf.AsSpan(start: 0, markSizeLength), mark, transactionLogSize);

			// The log stays until it is written: the changes of a check point that fails are written by the next one.
			_inMemoryStorage.WriteTransactionLogToSpan(buf.AsSpan(markSizeLength), truncateLog: false);

			await SeekToCommittedEnd().ConfigureAwait(false);

			await _stream.WriteAsync(buf, offset: 0, markSizeLength + transactionLogSize, _disposingToken.Token).ConfigureAwait(false);
			await _stream.FlushAsync(_disposingToken.Token).ConfigureAwait(false);

			_committedEnd = _stream.Position;
			_endsWithLevelZero = level == 0;
			_inMemoryStorage.TruncateTransactionLog();
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buf);
		}
	}

	/// <remarks>
	///     A request: the stream is rewritten only after a check point of level 0, and only when the overwritten and
	///     removed values in it take at least as many bytes as the current data. A rewrite then costs no more than the
	///     writes that made the garbage, and a storage that did not change is not rewritten.
	/// </remarks>
	public async ValueTask Shrink()
	{
		if (!_canShrink)
		{
			return;
		}

		var bytesBefore = _stream.Length;
		var garbage = bytesBefore - _inMemoryStorage.GetDataSize();

		if (garbage == 0 || garbage < _inMemoryStorage.GetDataSize())
		{
			return;
		}

		var stateIsInMemory = _endsWithLevelZero && _inMemoryStorage.GetTransactionLogSize() == 0;

		// A shrink that fails leaves the stream in a state that a start reads, but not where its end is.
		_committedEnd = null;
		_endsWithLevelZero = false;

		if (stateIsInMemory)
		{
			var streamEnd = GetStreamLength();
			await Rewrite(_inMemoryStorage, streamEnd, streamEnd).ConfigureAwait(false);
		}
		else
		{
			await RewriteFromStream().ConfigureAwait(false);
		}

		_committedEnd = _stream.Seek(offset: 0, SeekOrigin.End);

		CompactMemory();

		_canShrink = false;

		if (Logger.IsEnabled(Level.Debug))
		{
			await Logger.Write(
							Level.Debug, ShrunkEventId,
							$@"Storage is shrunk. Storage: [{(_stream as FileStream)?.Name:@storage}], BytesBefore: [{bytesBefore:@bytesBefore}], BytesAfter: [{_committedEnd:@bytesAfter}].")
						.ConfigureAwait(false);
		}
	}

#endregion

	protected virtual void Dispose(bool disposing)
	{
		if (!_disposed && disposing)
		{
			_disposingToken.Dispose();

			_inMemoryStorage?.Dispose();

			if (_disposeStream)
			{
				_stream.Dispose();
			}

			_disposed = true;
		}
	}

	protected virtual async ValueTask DisposeAsyncCore()
	{
		if (!_disposed)
		{
			_disposingToken.Dispose();

			_inMemoryStorage?.Dispose();

			if (_disposeStream)
			{
				await _stream.DisposeAsync().ConfigureAwait(false);
			}

			_disposed = true;
		}
	}

	/// <summary>
	///     Gives back the memory of the values that were overwritten or removed: the in-memory storage keeps every value it
	///     was given in its blocks, and one built from its data holds only the current values. Changes that are not
	///     committed live in those blocks too: while there are some, the storage stays as it is.
	/// </summary>
	private void CompactMemory()
	{
		if (_inMemoryStorage.GetTransactionLogSize() > 0)
		{
			return;
		}

		var dataSize = _inMemoryStorage.GetDataSize();
		var buf = ArrayPool<byte>.Shared.Rent(dataSize);

		try
		{
			_inMemoryStorage.WriteDataToSpan(buf.AsSpan(start: 0, dataSize));

			var compacted = InMemoryStorageBaselineFactory(buf.AsMemory(start: 0, dataSize));

			_inMemoryStorage.Dispose();
			_inMemoryStorage = compacted;
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buf);
		}
	}

	/// <summary>
	///     Puts the stream at the end of its last check point that was written completely: what a check point that failed
	///     left behind it is cut off. After a shrink that failed that end is found again as a start finds it: a final mark
	///     the shrink wrote may stand before the end of the stream and hide everything written behind it.
	/// </summary>
	private async ValueTask SeekToCommittedEnd()
	{
		if (_committedEnd is not { } committedEnd)
		{
			// Every check point this process wrote is current: none of them is rolled back. Only the end is needed; the
			// state in memory stays as it is.
			using (await ReadStream(rollbackLevel: int.MaxValue).ConfigureAwait(false)) { }

			_committedEnd = committedEnd = _stream.Length;
		}

		var length = _stream.Length;

		if (length != committedEnd)
		{
			_stream.SetLength(committedEnd);

			if (Logger.IsEnabled(Level.Info))
			{
				await Logger.Write(
								Level.Info, FailedCheckPointCutEventId,
								$@"Storage is cut back to the last complete check point after a check point failed. Storage: [{(_stream as FileStream)?.Name:@storage}], BytesBefore: [{length:@bytesBefore}], BytesAfter: [{committedEnd:@bytesAfter}].")
							.ConfigureAwait(false);
			}
		}

		_stream.Seek(committedEnd, SeekOrigin.Begin);
	}

	/// <summary>Reads the state up to the last check point that is not rolled back, and cuts the stream behind it.</summary>
	private async ValueTask<InMemoryStorage> ReadStream(int rollbackLevel)
	{
		var streamLength = GetStreamLength();

		if (streamLength == 0)
		{
			return InMemoryStorageFactory(false);
		}

		var buf = ArrayPool<byte>.Shared.Rent(streamLength + 8 * MaxInt32Length);

		try
		{
			var (end, streamEnd, _) = await ReadCheckPoints(buf, rollbackLevel).ConfigureAwait(false);

			if (streamEnd < streamLength)
			{
				_stream.SetLength(streamEnd);
				await _stream.FlushAsync(_disposingToken.Token).ConfigureAwait(false);

				// What follows the last committed transaction is gone: a level that was rolled back, the rest of an interrupted compaction, or a
				// check point whose write did not end.
				if (Logger.IsEnabled(Level.Warning))
				{
					var storageName = (_stream as FileStream)?.Name;

					await Logger.Write(
									Level.Warning,
									StorageCutEventId,
									$@"Storage is cut after the last committed transaction. Storage: [{storageName:@storage}], BytesBefore: [{streamLength:@bytesBefore}], BytesAfter: [{streamEnd:@bytesAfter}], RollbackLevel: [{rollbackLevel:@rollbackLevel}].")
								.ConfigureAwait(false);
				}
			}

			return InMemoryStorageBaselineFactory(buf.AsMemory(start: 0, end));
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buf);
		}
	}

	/// <summary>
	///     Rewrites a stream that has checkpoints above level 0 behind the last one of level 0, or changes in memory that
	///     are not committed: the memory does not hold the state to write, so it is read from the stream. The checkpoints
	///     above level 0 are kept as they are, so that a start can still roll them back.
	/// </summary>
	private async ValueTask RewriteFromStream()
	{
		var streamLength = GetStreamLength();
		var buf = ArrayPool<byte>.Shared.Rent(streamLength + 8 * MaxInt32Length);

		try
		{
			var (end, streamEnd, streamTotal) = await ReadCheckPoints(buf, rollbackLevel: 0).ConfigureAwait(false);

			if (streamTotal < streamLength)
			{
				_stream.SetLength(streamTotal);
			}

			using var data = InMemoryStorageBaselineFactory(buf.AsMemory(start: 0, end));

			if (data.GetDataSize() < end)
			{
				await Rewrite(data, streamEnd, streamTotal).ConfigureAwait(false);
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buf);
		}
	}

	private int GetStreamLength()
	{
		// A storage is held in memory whole: a longer stream was not written by it.
		if (_stream.Length > MaxStreamLength)
		{
			throw GetIncorrectDataFormatException();
		}

		return (int)_stream.Length;
	}

	/// <summary>
	///     Reads the check points one after another into <paramref name="buf" />. <c>End</c> is the length there of those
	///     that are not rolled back, <c>StreamEnd</c> is where they end in the stream, and <c>StreamTotal</c> is where the
	///     last complete one ends.
	/// </summary>
	private async ValueTask<(int End, int StreamEnd, int StreamTotal)> ReadCheckPoints(byte[] buf, int rollbackLevel)
	{
		var token = _disposingToken.Token;
		var memoryOffset = 0;
		var total = 0;
		var end = 0;
		var streamTotal = 0;
		var streamEnd = 0;

		_stream.Seek(offset: 0, SeekOrigin.Begin);

		while (true)
		{
			var len = await _stream.ReadAsync(buf, memoryOffset, count: 1, token).ConfigureAwait(false);

			if (len == 0)
			{
				break;
			}

			var byteMark = buf[memoryOffset];

			if (byteMark == FinalMark)
			{
				break;
			}

			if (byteMark == SkipMark)
			{
				continue;
			}

			var levelLength = GetLength(byteMark);

			// A record cut short by the end of the stream is the rest of a check point whose write did not end: it is not
			// committed, and what follows the last committed one is cut off below.
			if (!await ReadFully(buf, memoryOffset + 1, levelLength - 1, token).ConfigureAwait(false))
			{
				break;
			}

			var level = Decode(buf.AsSpan(memoryOffset, levelLength));

			if (!await ReadFully(buf, memoryOffset, count: 1, token).ConfigureAwait(false))
			{
				break;
			}

			var sizeLength = GetLength(buf[memoryOffset]);

			if (!await ReadFully(buf, memoryOffset + 1, sizeLength - 1, token).ConfigureAwait(false))
			{
				break;
			}

			var size = Decode(buf.AsSpan(memoryOffset, sizeLength));

			if (level == SkipBlockMark)
			{
				_stream.Seek(size, SeekOrigin.Current);

				continue;
			}

			// A check point has an odd mark (its level and one); the even marks are the control records above.
			if ((level & 1) == 0)
			{
				throw GetIncorrectDataFormatException();
			}

			// A size beyond the end of the stream is the size of a cut record.
			if (size > _stream.Length - _stream.Position || !await ReadFully(buf, memoryOffset, size, token).ConfigureAwait(false))
			{
				break;
			}

			total += size;
			streamTotal = (int)_stream.Position; // The offset in the file: the bytes jumped over by a skip block count.
			memoryOffset += size;

			if (level >> 1 <= rollbackLevel)
			{
				end = total;
				streamEnd = streamTotal;
			}
		}

		return (end, streamEnd, streamTotal);
	}

	/// <summary>
	///     Writes <paramref name="data" /> in place of everything before <paramref name="streamEnd" />, and keeps what is
	///     between it and <paramref name="streamTotal" />. The new content is written behind the old one first, so a rewrite
	///     that is interrupted at any write leaves a stream that a start reads.
	/// </summary>
	private async ValueTask Rewrite(InMemoryStorage data, int streamEnd, int streamTotal)
	{
		var token = _disposingToken.Token;
		var dataSize = data.GetDataSize();
		var tranSize = streamTotal - streamEnd;
		var buf = ArrayPool<byte>.Shared.Rent(dataSize + tranSize + 8 * MaxInt32Length);

		try
		{
			buf[0] = FinalMark;
			var memoryOffset = FinalMarkLength;

			var controlDataSize = dataSize > 0 ? GetMarkSizeLength(mark: 1, dataSize) : 0;

			if (dataSize > 0)
			{
				WriteMarkSize(buf.AsSpan(memoryOffset, controlDataSize), mark: 1, dataSize);
				memoryOffset += controlDataSize;

				data.WriteDataToSpan(buf.AsSpan(memoryOffset, dataSize));
				memoryOffset += dataSize;
			}

			if (tranSize > 0)
			{
				_stream.Seek(streamEnd, SeekOrigin.Begin);
				var count = await _stream.ReadAsync(buf, memoryOffset, tranSize, token).ConfigureAwait(false);
				Infra.Assert(count == tranSize);
				memoryOffset += tranSize;
			}

			buf[memoryOffset] = FinalMark;
			memoryOffset += FinalMarkLength;

			_stream.Seek(offset: 0, SeekOrigin.End);
			var extLength = FinalMarkLength + controlDataSize + dataSize + tranSize;
			await _stream.WriteAsync(buf, offset: 0, extLength, token).ConfigureAwait(false);
			await _stream.FlushAsync(token).ConfigureAwait(false);

			var bypassLength = streamTotal + FinalMarkLength;
			var initBlockLength1 = GetMarkSizeLength(SkipBlockMark, bypassLength);
			var initBlockLength = bypassLength < initBlockLength1 ? bypassLength : initBlockLength1;
			Array.Clear(buf, memoryOffset, initBlockLength);

			if (bypassLength >= initBlockLength1)
			{
				bypassLength -= initBlockLength1;
				var initBlockLength2 = GetMarkSizeLength(SkipBlockMark, bypassLength);
				var delta = initBlockLength1 - initBlockLength2;
				WriteMarkSize(buf.AsSpan(memoryOffset + delta, initBlockLength - delta), SkipBlockMark, bypassLength);
			}

			_stream.Seek(offset: 0, SeekOrigin.Begin);
			await _stream.WriteAsync(buf, memoryOffset, initBlockLength, token).ConfigureAwait(false);
			await _stream.FlushAsync(token).ConfigureAwait(false);

			var bufOffset = FinalMarkLength + initBlockLength;
			var bufLength = controlDataSize + dataSize + tranSize + FinalMarkLength - initBlockLength;

			if (bufLength > 0)
			{
				await _stream.WriteAsync(buf, bufOffset, bufLength, token).ConfigureAwait(false);
				await _stream.FlushAsync(token).ConfigureAwait(false);
			}

			_stream.Seek(offset: 0, SeekOrigin.Begin);
			await _stream.WriteAsync(buf, FinalMarkLength, initBlockLength, token).ConfigureAwait(false);
			await _stream.FlushAsync(token).ConfigureAwait(false);

			_stream.SetLength(controlDataSize + dataSize + tranSize);
			await _stream.FlushAsync(token).ConfigureAwait(false);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buf);
		}
	}

	/// <summary>Reads <paramref name="count" /> bytes; <see langword="false" /> when the stream ends before.</summary>
	private async ValueTask<bool> ReadFully(byte[] buffer,
											int offset,
											int count,
											CancellationToken token)
	{
		while (count > 0)
		{
			var read = await _stream.ReadAsync(buffer, offset, count, token).ConfigureAwait(false);

			if (read == 0)
			{
				return false;
			}

			offset += read;
			count -= read;
		}

		return true;
	}

	/// <summary>The length of the encoded number that starts with <paramref name="first" />.</summary>
	/// <exception cref="PersistenceException">The byte starts no encoded number: the data is not a storage.</exception>
	private static int GetLength(byte first)
	{
		try
		{
			return Encode.GetLength(first);
		}
		catch (ArgumentException ex)
		{
			throw GetIncorrectDataFormatException(ex);
		}
	}

	/// <exception cref="PersistenceException">The bytes are no encoded number: the data is not a storage.</exception>
	private static int Decode(ReadOnlySpan<byte> span)
	{
		try
		{
			return Encode.Decode(span);
		}
		catch (ArgumentException ex)
		{
			throw GetIncorrectDataFormatException(ex);
		}
	}

	private static int GetMarkSizeLength(int mark, int? size = null) => Encode.GetEncodedLength(mark) + (size is { } s ? Encode.GetEncodedLength(s) : 0);

	private static void WriteMarkSize(Span<byte> span, int mark, int? size = null)
	{
		Encode.WriteEncodedValue(span, mark);

		if (size is { } s)
		{
			Encode.WriteEncodedValue(span[Encode.GetEncodedLength(mark)..], s);
		}
	}

	private static PersistenceException GetIncorrectDataFormatException(Exception? ex = null) => new(Resources.Exception_IncorrectDataFormat, ex);
}
