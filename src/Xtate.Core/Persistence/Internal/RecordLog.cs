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

using Xtate.Persistence.Services;

namespace Xtate.Persistence.Internal;

/// <summary>
///     Records in a storage that only grow: each record has its type, a number, and the values written into it. The
///     records appended since the last commit become durable together, or none of them does. Reading the log replays it
///     from the first record; rewriting it keeps only what is still true and shrinks the storage. Whoever uses the log
///     writes one record at a time.
/// </summary>
internal sealed class RecordLog(ITransactionalStorage storage)
{
	private const int TypeKey = 0;

	private readonly Bucket _bucket = new(storage);

	/// <summary>
	///     The number of the records a failed commit keeps: those that are durable, and those that stay whether they are
	///     written or not (<see cref="Keep" />), which the storage writes with its next check point.
	/// </summary>
	private int _committed;

	/// <summary>The number of the records; the next record gets it as its number.</summary>
	public int Count { get; private set; }

	/// <summary>The record with the number, to read what was written into it.</summary>
	public Bucket this[int number] => _bucket.Nested(number);

	/// <summary>Reads the records in the order they were written. The log is durable up to the last of them.</summary>
	public IEnumerable<(int Number, int Type, Bucket Record)> Read()
	{
		for (;; Count++)
		{
			var record = _bucket.Nested(Count);

			if (!record.TryGet(TypeKey, out int type))
			{
				break;
			}

			yield return (Count, type, record);
		}

		_committed = Count;
	}

	/// <summary>A new record of the type: it becomes durable with the next <see cref="Commit" />.</summary>
	public Bucket Append(int type)
	{
		var record = _bucket.Nested(Count++);
		record.Add(TypeKey, type);

		return record;
	}

	/// <summary>
	///     The records appended so far stay, whatever happens to the next <see cref="Commit" />: the first one that succeeds
	///     makes them durable. For what has happened already and cannot be refused any more.
	/// </summary>
	public void Keep() => _committed = Count;

	/// <summary>
	///     Makes the records appended since the last commit durable; if that fails, none of them was appended but those that
	///     stay (<see cref="Keep" />).
	/// </summary>
	public async ValueTask Commit()
	{
		var committed = _committed;

		try
		{
			await storage.CheckPoint(level: 0).ConfigureAwait(false);

			_committed = Count;
		}
		catch
		{
			while (Count > committed)
			{
				_bucket.RemoveSubtree(--Count);
			}

			throw;
		}
	}

	/// <summary>
	///     When the log holds more records than the <paramref name="currentRecords" /> that tell what is true now, removes
	///     every record, lets <paramref name="appendCurrent" /> append those, makes them durable and shrinks the storage.
	///     The records are numbered anew from zero. A log that holds no more records than that is left as it is.
	/// </summary>
	public async ValueTask Compact(int currentRecords, Action appendCurrent)
	{
		if (Count <= currentRecords)
		{
			return;
		}

		_bucket.RemoveSubtree(Bucket.RootKey);
		Count = 0;

		appendCurrent();

		Infra.Assert(Count == currentRecords);

		// The old records are gone: the new ones stay as they are now even when the write fails.
		Keep();

		await storage.CheckPoint(level: 0).ConfigureAwait(false);
		await storage.Shrink().ConfigureAwait(false);
	}
}
