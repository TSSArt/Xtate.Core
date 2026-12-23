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

#if NET
using System.IO;
using Xtate.Logging;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     Small committed writes can share a pooled block across checkpoints.
/// </summary>
[TestClass]
public class StreamStorageMemoryGrowthDefectTest
{
	[TestMethod]
	public async Task OverwritingOneValueWithCommitsAndShrinks_DoesNotTakeANewBlockForEveryCommit()
	{
		byte[] key = [1];
		byte[] value = [0];

		await using var storage = new StreamStorage(new MemoryStream())
								  {
									  InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
									  InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
									  Logger = Mock.Of<ILogger<StreamStorage>>()
								  };
		await storage.InitializeAsync();

		// Everything below completes synchronously on this thread: a MemoryStream never suspends.
		var thread = Environment.CurrentManagedThreadId;
		var before = GC.GetAllocatedBytesForCurrentThread();

		for (var i = 0; i < 2000; i++)
		{
			value[0] = (byte)(i % 100 + 1);
			storage.Set(key, value);
			await storage.CheckPoint(0);

			if (i % 100 == 99)
			{
				await storage.Shrink();
			}
		}

		var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.AreEqual(thread, Environment.CurrentManagedThreadId, message: "The measurement is of one thread.");
		Assert.AreEqual(expected: 100, storage.Get(key).Span[0]);
		Assert.IsLessThan(upperBound: 2_000_000L, allocated, message: "2000 commits of one byte: the storage holds one value, not a pooled block of 4 KB for every commit.");
	}
}
#endif
