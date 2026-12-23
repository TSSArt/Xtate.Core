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

using System.Threading;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class ExtDictionaryConcurrencyDefectTest
{
	[ThreadStatic]
	private static bool _isAdding;

	/// <summary>
	///     The value is added after the reader missed it among the values and before it looks among the pending entries:
	///     the pending entry is gone by then, and the value is there.
	/// </summary>
	[TestMethod]
	public async Task TryGetValueAsync_ValueAddedBetweenItsTwoLookups_IsFound()
	{
		var comparer = new InterceptingComparer();
		var dictionary = new ExtDictionary<string, int>(comparer) { ["other"] = 1 };
		dictionary.TryAddPending("key");

		// The first lookup hashes the key for the values, the second one for the pending entries.
		comparer.BeforeHash(number: 2, () => dictionary.TryAdd(key: "key", value: 42));

		Assert.AreEqual((true, 42), await dictionary.TryGetValueAsync("key"));
	}

	/// <summary>Who waits for a value goes on by itself: the work it does next does not hold up the one who adds the value.</summary>
	[TestMethod]
	public async Task TryAdd_SomeoneWaitsForTheValue_DoesNotRunTheWorkOfTheWaiter()
	{
		var dictionary = new ExtDictionary<string, int>();
		dictionary.TryAddPending("key");
		var ranInsideAdd = WaitForValue(dictionary);

		_isAdding = true;

		try
		{
			dictionary.TryAdd(key: "key", value: 42);
		}
		finally
		{
			_isAdding = false;
		}

		Assert.IsFalse(await ranInsideAdd);
	}

	private static async Task<bool> WaitForValue(ExtDictionary<string, int> dictionary)
	{
		await dictionary.TryGetValueAsync("key").ConfigureAwait(false);

		return _isAdding;
	}

	private sealed class InterceptingComparer : IEqualityComparer<string>
	{
		private Action? _action;

		private int _hashesLeft;

	#region Interface IEqualityComparer<string>

		public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);

		public int GetHashCode(string obj)
		{
			if (_action is { } action && --_hashesLeft == 0)
			{
				_action = null;
				action();
			}

			return StringComparer.Ordinal.GetHashCode(obj);
		}

	#endregion

		/// <summary>Runs the action once, right before the hash with this number, counted from now, is computed.</summary>
		public void BeforeHash(int number, Action action)
		{
			_hashesLeft = number;
			_action = action;
		}
	}
}
