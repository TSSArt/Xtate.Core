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
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A key is put together on the stack, however much of the last eight bytes of its path is in use: every step of a
///     persisted state machine reads many of them.
/// </summary>
[TestClass]
public class BucketAllocationTest
{
	[TestMethod]
	[DataRow("")]
	[DataRow("a")]
	[DataRow("abcdef")]
	[DataRow("a-key-that-is-much-longer-than-eight-bytes")]
	public void TryGet_AllocatesNothing(string parent)
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var bucket = new Bucket(storage).Nested(parent);
		bucket.Add(key: 1, value: "value");

		// The first read creates what is created once: the converter of the key type and the block of the storage.
		Assert.IsTrue(bucket.TryGet(key: 1, out _));

		var before = GC.GetAllocatedBytesForCurrentThread();

		for (var i = 0; i < 1000; i++)
		{
			bucket.TryGet(key: 1, out _);
		}

		var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.AreEqual(expected: 0L, allocated);
	}
}
#endif
