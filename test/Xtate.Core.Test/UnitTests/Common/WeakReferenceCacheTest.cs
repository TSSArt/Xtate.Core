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

using System.Runtime.CompilerServices;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class WeakReferenceCacheTest
{
	private static readonly TimeSpan MinLifetime = TimeSpan.FromMinutes(1);

	private readonly SchedulerClock _clock = new();

	[TestMethod]
	public void UnknownKey_HasNoValue()
	{
		var cache = CreateCache();

		Assert.IsFalse(cache.TryGetValue(key: "key", out var value));
		Assert.IsNull(value);
	}

	[TestMethod]
	public void Set_ReplacesTheValue()
	{
		var cache = CreateCache();
		var second = new object();

		cache.Set(key: "key", new object());
		cache.Set(key: "key", second);

		Assert.IsTrue(cache.TryGetValue(key: "key", out var value));
		Assert.AreSame(second, value);
	}

	[TestMethod]
	public void UnusedValue_IsKeptDuringTheMinLifetime()
	{
		var cache = CreateCache();
		var reference = SetNewValue(cache, key: "key");

		_clock.Advance(MinLifetime - TimeSpan.FromTicks(1));
		Collect();

		Assert.IsTrue(IsAlive(reference));
		GC.KeepAlive(cache);
	}

	[TestMethod]
	public void UnusedValue_IsCollectedAfterTheMinLifetime()
	{
		var cache = CreateCache();
		var reference = SetNewValue(cache, key: "key");

		_clock.Advance(MinLifetime);
		Collect();

		Assert.IsFalse(IsAlive(reference));
		Assert.IsFalse(cache.TryGetValue(key: "key", out _));
	}

	[TestMethod]
	public void Use_StartsTheMinLifetimeAgain()
	{
		var cache = CreateCache();
		var reference = SetNewValue(cache, key: "key");

		_clock.Advance(TimeSpan.FromSeconds(40));
		Use(cache, key: "key");
		_clock.Advance(TimeSpan.FromSeconds(40));
		Collect();

		Assert.IsTrue(IsAlive(reference));

		_clock.Advance(TimeSpan.FromSeconds(20));
		Collect();

		Assert.IsFalse(IsAlive(reference));
		GC.KeepAlive(cache);
	}

	[TestMethod]
	public void ValueThatIsInUse_IsReturnedAfterTheMinLifetime()
	{
		var cache = CreateCache();
		var used = new object();

		cache.Set(key: "key", used);
		_clock.Advance(MinLifetime);
		Collect();

		Assert.IsTrue(cache.TryGetValue(key: "key", out var value));
		Assert.AreSame(used, value);
		GC.KeepAlive(used);
	}

	/// <summary>A value that was released but not collected is kept again when it is used.</summary>
	[TestMethod]
	public void ReleasedValueThatIsUsedAgain_IsKeptForANewMinLifetime()
	{
		var cache = CreateCache();
		var reference = SetAndReleaseValueInUse(cache, key: "key");

		Collect();

		Assert.IsTrue(IsAlive(reference));
		GC.KeepAlive(cache);
	}

	[TestMethod]
	public void EntryOfACollectedValue_IsRemoved()
	{
		var cache = CreateCache();
		var key = SetNewValueWithNewKey(cache);

		_clock.Advance(MinLifetime);
		Collect();

		Assert.IsFalse(IsAlive(key), message: "The cache still has the key.");
		GC.KeepAlive(cache);
	}

	/// <summary>The cleaner must not keep the cache, and with it every value, in memory.</summary>
	[TestMethod]
	public void CacheThatNobodyUses_IsCollected()
	{
		var reference = CreateAbandonedCache();

		Collect();

		Assert.IsFalse(IsAlive(reference));
	}

	private WeakReferenceCache<object, object> CreateCache() => new(MinLifetime, _clock);

	// The methods below are not inlined: a debug build keeps the local variables of a method alive until its end.

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static bool IsAlive(WeakReference<object> reference) => reference.TryGetTarget(out _);

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static WeakReference<object> SetNewValue(WeakReferenceCache<object, object> cache, object key)
	{
		var value = new object();
		cache.Set(key, value);

		return new WeakReference<object>(value);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static WeakReference<object> SetNewValueWithNewKey(WeakReferenceCache<object, object> cache)
	{
		var key = new object();
		cache.Set(key, new object());

		return new WeakReference<object>(key);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void Use(WeakReferenceCache<object, object> cache, object key) => Assert.IsTrue(cache.TryGetValue(key, out _));

	[MethodImpl(MethodImplOptions.NoInlining)]
	private WeakReference<object> SetAndReleaseValueInUse(WeakReferenceCache<object, object> cache, object key)
	{
		var value = new object();
		cache.Set(key, value);

		_clock.Advance(MinLifetime);
		Collect();
		Use(cache, key);
		GC.KeepAlive(value);

		return new WeakReference<object>(value);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private WeakReference<object> CreateAbandonedCache()
	{
		var cache = CreateCache();
		SetNewValue(cache, key: "key");

		return new WeakReference<object>(cache);
	}

	/// <summary>One collection runs the cleaner, which releases the values, the next one takes them, and one more removes their entries.</summary>
	private static void Collect()
	{
		for (var i = 0; i < 4; i++)
		{
			GC.Collect();
			GC.WaitForPendingFinalizers();
		}
	}
}
