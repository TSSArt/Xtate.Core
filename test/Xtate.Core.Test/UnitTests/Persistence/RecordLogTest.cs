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

using Xtate.Core.Test.DevTests;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class RecordLogTest
{
	private const int ValueKey = 1;

	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	[TestMethod]
	public async Task Compact_LogWithMoreRecordsThanWhatIsTrue_KeepsOnlyTheNewRecords()
	{
		await Write(10, 11, 12);

		await using (var storage = await Open())
		{
			var log = new RecordLog(storage);
			_ = log.Read().ToList();

			await log.Compact(currentRecords: 1, () => log.Append(type: 2).Add(ValueKey, value: 20));
		}

		CollectionAssert.AreEqual(new[] { (0, 2, 20) }, await ReadAll());
	}

	[TestMethod]
	public async Task Compact_LogWithNoMoreRecordsThanWhatIsTrue_IsLeftAsItIs()
	{
		await Write(10, 11);

		await using (var storage = await Open())
		{
			var log = new RecordLog(storage);
			_ = log.Read().ToList();

			await log.Compact(currentRecords: 2, () => Assert.Fail("The log must not be rewritten."));
		}

		CollectionAssert.AreEqual(new[] { (0, 1, 10), (1, 1, 11) }, await ReadAll());
	}

	[TestMethod]
	public async Task Append_AfterCompact_NumbersTheRecordsOnFromTheNewRecords()
	{
		await Write(10, 11, 12);

		await using (var storage = await Open())
		{
			var log = new RecordLog(storage);
			_ = log.Read().ToList();

			await log.Compact(currentRecords: 1, () => log.Append(type: 2).Add(ValueKey, value: 20));

			log.Append(type: 3).Add(ValueKey, value: 30);
			await log.Commit();
		}

		CollectionAssert.AreEqual(new[] { (0, 2, 20), (1, 3, 30) }, await ReadAll());
	}

	private async Task Write(params int[] values)
	{
		await using var storage = await Open();

		var log = new RecordLog(storage);

		foreach (var value in values)
		{
			log.Append(type: 1).Add(ValueKey, value);
		}

		await log.Commit();
	}

	private async Task<List<(int Number, int Type, int Value)>> ReadAll()
	{
		await using var storage = await Open();

		return [.. from entry in new RecordLog(storage).Read() select (entry.Number, entry.Type, entry.Record.GetInt32(ValueKey))];
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "test", section: null, key: "log");
}
