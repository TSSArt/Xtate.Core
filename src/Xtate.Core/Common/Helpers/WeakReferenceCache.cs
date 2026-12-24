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

using System.Runtime.InteropServices;

namespace Xtate;

/// <summary>
///     A thread-safe cache that keeps a value for at least a minimum lifetime after its last use. Then it holds
///     the value by a weak reference only: the value stays available while somebody else uses it, until the garbage
///     collector
///     takes it.
/// </summary>
/// <remarks>
///     There is no timer: the finalizer of a <see cref="Cleaner" /> releases the values whose time is up and removes the
///     entries of the collected ones after a full garbage collection. Until then a value stays longer. The number of
///     entries is
///     not limited: within the minimum lifetime all of them are in memory.
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal sealed class WeakReferenceCache<TKey, TValue> where TKey : notnull where TValue : class
{
	private readonly ConcurrentDictionary<TKey, Entry> _entries = new();

	private readonly TimeSpan _minLifetime;

	private readonly TimeProvider _timeProvider;

	/// <param name="minLifetime">How long a value is kept after it was set or returned the last time.</param>
	/// <param name="timeProvider">The clock.</param>
	public WeakReferenceCache(TimeSpan minLifetime, TimeProvider timeProvider)
	{
		_minLifetime = minLifetime;
		_timeProvider = timeProvider;

		_ = new Cleaner(this);
	}

	/// <summary>Returns the value of the key if it is still in memory. Its minimum lifetime starts again.</summary>
	public bool TryGetValue(TKey key, [NotNullWhen(true)] out TValue? value)
	{
		if (_entries.TryGetValue(key, out var entry))
		{
			return entry.TryUse(_timeProvider.GetTimestamp(), out value);
		}

		value = null;

		return false;
	}

	/// <summary>Sets the value of the key. It replaces the value the key has.</summary>
	public void Set(TKey key, TValue value) => _entries[key] = new Entry(value, _timeProvider.GetTimestamp());

	private void Clean()
	{
		foreach (var pair in _entries)
		{
			if (!pair.Value.ReleaseUnused(_timeProvider, _minLifetime))
			{
				// Only this entry: the key may have got a new value meanwhile.
				_entries.TryRemove(pair);
			}
		}
	}

	private sealed class Entry(TValue value, long lastUse) : WeakReference(value)
	{
		private long _lastUse = lastUse;

		/// <summary>Keeps the value in memory during its minimum lifetime.</summary>

		// ReSharper disable once NotAccessedField.Local
		private TValue? _strongReference = value;

		public bool TryUse(long now, [NotNullWhen(true)] out TValue? value)
		{
			// Together with ReleaseUnused: it must not release a value that is used at this moment.
			lock (this)
			{
				value = (TValue?)Target;

				if (value is null)
				{
					return false;
				}

				_strongReference = value;
				_lastUse = now;

				return true;
			}
		}

		/// <summary>Releases the value if its time is up.</summary>
		/// <returns><see langword="false" /> if the value is collected already.</returns>
		public bool ReleaseUnused(TimeProvider timeProvider, TimeSpan minLifetime)
		{
			lock (this)
			{
				if (timeProvider.GetElapsedTime(_lastUse) >= minLifetime)
				{
					_strongReference = null;
				}

				return IsAlive;
			}
		}
	}

	/// <summary>
	///     Nobody refers to it, so its finalizer runs after a garbage collection, and it registers itself for the next one
	///     while the
	///     cache is in use.
	/// </summary>
	private sealed class Cleaner(WeakReferenceCache<TKey, TValue> cache)
	{
		// Not a WeakReference: it has a finalizer too, which may run before this one.
		private GCHandle _cache = GCHandle.Alloc(cache, GCHandleType.Weak);

		~Cleaner()
		{
			// .NET Framework finalizes every object when it unloads a domain, until none is left: one that registers itself again would
			// never let it end.
			if (Environment.HasShutdownStarted || AppDomain.CurrentDomain.IsFinalizingForUnload())
			{
				return;
			}

			if (_cache.Target is WeakReferenceCache<TKey, TValue> cache)
			{
				cache.Clean();

				GC.ReRegisterForFinalize(this);
			}
			else
			{
				_cache.Free();
			}
		}
	}
}
