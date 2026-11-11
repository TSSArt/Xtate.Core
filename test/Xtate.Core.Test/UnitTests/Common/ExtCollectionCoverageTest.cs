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

using System.Collections;
using System.Reflection;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class ExtCollectionCoverageTest
{
	[TestMethod]
	public void RemovingTheOnlyValueRemovesTheGroupAndDecrementsTheCount()
	{
		var collection = new ExtCollection<string, string>();
		collection.Add(value1: "key", value2: "value");
		Assert.IsTrue(collection.Remove(value1: "key", value2: "value"));
		Assert.AreEqual(expected: 0, collection.Count);
		Assert.IsFalse(collection.TryRemoveGroup(value: "key", out _));
	}

	[TestMethod]
	public void GetOrAddKeepsAValuePublishedWhileItsFactoryWasRunning()
	{
		var dictionary = new ExtDictionary<string, int>();
		var calls = 0;
		var actual = dictionary.GetOrAdd(
			key: "key", (_, _) =>
						{
							calls++;
							dictionary["key"] = 42;

							return 7;
						}, factoryArgument: 0);
		Assert.AreEqual(expected: 42, actual);
		Assert.AreEqual(expected: 1, calls);
		Assert.AreEqual(
			expected: 0, dictionary.UpdateOrRemove(key: "missing", (_, _, _) => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(), factoryArgument: 0));
	}

	[TestMethod]
	public void RemovingAnAbsentValueFromAMultiValueKeyDoesNotChangeTheCount()
	{
		var collection = new ExtCollection<string, string>();
		collection.Add(value1: "key", value2: "first");
		collection.Add(value1: "key", value2: "second");
		Assert.IsFalse(collection.Remove(value1: "key", value2: "missing"));
		Assert.AreEqual(expected: 2, collection.Count);
		Assert.IsTrue(collection.TryRemoveGroup(value: "key", out var values));
		CollectionAssert.AreEqual(new[] { "first", "second" }, values.ToArray());
	}

	[TestMethod]
	public void ExtDictionaryRetriesUpdateAndDeleteWhenFactoriesObserveACompetingChange()
	{
		var dictionary = new ExtDictionary<string, int> { ["key"] = 1 };
		var updates = 0;
		Assert.AreEqual(
			expected: 11, dictionary.UpdateOrRemove(
				key: "key", (_, _, _) => false, (_, value, _) =>
												{
													if (++updates == 1) dictionary["key"] = 10;

													return value + 1;
												}, factoryArgument: 0));
		Assert.AreEqual(expected: 2, updates);
		var deletes = 0;
		Assert.AreEqual(
			expected: 0, dictionary.UpdateOrRemove(
				key: "key", (_, _, _) =>
							{
								if (++deletes == 1) dictionary["key"] = 20;

								return true;
							}, (_, value, _) => value, factoryArgument: 0));
		Assert.AreEqual(expected: 2, deletes);
		Assert.IsTrue(dictionary.IsEmpty);
	}

	[TestMethod]
	public async Task ExtDictionarySharesPendingLookupAndReturnsMissingResultWithoutRegistration()
	{
		var dictionary = new ExtDictionary<string, int>();
		Assert.IsFalse((await dictionary.TryGetValueAsync("missing")).Found);
		Assert.IsTrue(dictionary.TryAddPending("pending"));
		var first = dictionary.TryGetValueAsync("pending").AsTask();
		var second = dictionary.TryGetValueAsync("pending").AsTask();
		Assert.AreSame(first, second);
		dictionary["pending"] = 42;
		Assert.AreEqual((true, 42), await first);
		Assert.AreEqual((true, 42), await second);
	}

	[TestMethod]
	public void EmptyExtCollectionSupportsEnumerationAndMissingRemoval()
	{
		var collection = new ExtCollection<int, string>();
		Assert.IsEmpty(collection);
		Assert.IsFalse(collection.Remove(value1: 1, value2: "missing"));
		collection.Add(value1: 2, value2: "other");
		Assert.IsFalse(collection.Remove(value1: 1, value2: "missing"));
		Assert.AreEqual(expected: 1, collection.Count);
	}

	[TestMethod]
	public async Task ExtDictionaryCompletesPendingLookupWhenValueIsAddedUpdatedOrRemoved()
	{
		var dictionary = new ExtDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		Assert.IsTrue(dictionary.IsEmpty);
		Assert.IsTrue(dictionary.TryAddPending("alpha"));
		Assert.IsFalse(dictionary.TryAddPending("ALPHA"));

		var pendingAdd = dictionary.TryGetValueAsync("ALPHA").AsTask();
		Assert.IsFalse(pendingAdd.IsCompleted);

		dictionary["Alpha"] = 1;

		var added = await pendingAdd;
		Assert.IsTrue(added.Found);
		Assert.AreEqual(expected: 1, added.Value);
		Assert.IsTrue(dictionary.TryGetValue(key: "alpha", out var current));
		Assert.AreEqual(expected: 1, current);

		Assert.IsTrue(dictionary.TryAddPending("beta"));
		var pendingAddOrUpdate = dictionary.TryGetValueAsync("BETA").AsTask();
		Assert.AreEqual(expected: 3, dictionary.AddOrUpdate(key: "beta", static (_, arg) => arg, static (_, value, arg) => value + arg, factoryArgument: 3));

		var addedByAddOrUpdate = await pendingAddOrUpdate;
		Assert.IsTrue(addedByAddOrUpdate.Found);
		Assert.AreEqual(expected: 3, addedByAddOrUpdate.Value);
		Assert.AreEqual(expected: 3, dictionary.AddOrUpdate(key: "ALPHA", static (_, arg) => arg, static (_, value, arg) => value + arg, factoryArgument: 2));

		Assert.IsTrue(dictionary.TryAddPending("alpha"));
		var pendingRemove = dictionary.TryGetValueAsync("missing").AsTask();
		Assert.IsTrue(dictionary.TryRemovePair(key: "alpha", value: 3));
		Assert.IsFalse(dictionary.IsEmpty);
		Assert.IsFalse(dictionary.TryRemove(key: "missing", out _));

		var removed = await pendingRemove;
		Assert.IsFalse(removed.Found);
		Assert.AreEqual(expected: 0, removed.Value);
		Assert.IsTrue(dictionary.TryRemove(key: "beta", out _));
		Assert.IsTrue(dictionary.IsEmpty);
	}

	[TestMethod]
	public void ExtDictionaryCoversGetOrAddUpdateOrRemoveTakeAndEnumeration()
	{
		var dictionary = new ExtDictionary<string, int>();

		Assert.AreEqual(expected: 10, dictionary.GetOrAdd(key: "one", static (_, arg) => arg, factoryArgument: 10));
		Assert.AreEqual(expected: 10, dictionary.GetOrAdd(key: "one", static (_, arg) => arg, factoryArgument: 20));
		Assert.AreEqual(expected: 15, dictionary.UpdateOrRemove(key: "one", static (_, value, _) => value < 0, static (_, value, arg) => value + arg, factoryArgument: 5));
		Assert.AreEqual(expected: 1, dictionary.Count);
		CollectionAssert.AreEqual(new[] { "one" }, dictionary.Keys.ToArray());
		CollectionAssert.AreEqual(new[] { 15 }, dictionary.Values.ToArray());
		CollectionAssert.AreEqual(new[] { "one=15" }, dictionary.Select(pair => $"{pair.Key}={pair.Value}").ToArray());

		Assert.AreEqual(expected: 0, dictionary.UpdateOrRemove(key: "one", static (_, value, arg) => value == arg, static (_, value, _) => value, factoryArgument: 15));
		Assert.IsFalse(dictionary.TryGetValue(key: "one", out _));

		dictionary.TryAdd(key: "take", value: 99);
		Assert.IsTrue(dictionary.TryTake(out var key, out var value));
		Assert.AreEqual(expected: "take", key);
		Assert.AreEqual(expected: 99, value);
		Assert.IsFalse(dictionary.TryTake(out _, out _));
		Assert.ThrowsExactly<KeyNotFoundException>([ExcludeFromCodeCoverage]() => _ = dictionary["missing"]);
	}

	[TestMethod]
	public void ExtDictionaryReflectionCoversPropertyIndexerAndEnumerationEntryPoints()
	{
		var emptyDictionary = new ExtDictionary<string, int>();
		var emptyType = emptyDictionary.GetType();

		Assert.AreEqual(expected: 0, emptyType.GetProperty(nameof(emptyDictionary.Count))!.GetValue(emptyDictionary));
		Assert.AreEqual(expected: 0, ((ICollection<string>)emptyType.GetProperty(nameof(emptyDictionary.Keys))!.GetValue(emptyDictionary)!).Count);
		Assert.AreEqual(expected: 0, ((ICollection<int>)emptyType.GetProperty(nameof(emptyDictionary.Values))!.GetValue(emptyDictionary)!).Count);
		Assert.IsFalse(((IEnumerator<KeyValuePair<string, int>>)emptyType.GetMethod(nameof(emptyDictionary.GetEnumerator))!.Invoke(emptyDictionary, parameters: null)!).MoveNext());

		AssertIndexerThrows<KeyNotFoundException>(emptyType, emptyDictionary, key: "missing");
		AssertIndexerThrows<KeyNotFoundException>(emptyType, emptyDictionary, key: null);

		var dictionary = new ExtDictionary<string, int> { ["one"] = 1 };
		var type = dictionary.GetType();

		Assert.AreEqual(expected: 1, type.GetProperty(nameof(dictionary.Count))!.GetValue(dictionary));
		Assert.AreEqual(expected: 1, ((ICollection<string>)type.GetProperty(nameof(dictionary.Keys))!.GetValue(dictionary)!).Count);
		Assert.AreEqual(expected: 1, ((ICollection<int>)type.GetProperty(nameof(dictionary.Values))!.GetValue(dictionary)!).Count);
		Assert.AreEqual(expected: 1, type.GetProperty("Item")!.GetValue(dictionary, ["one"]));

		var genericEnumerator = (IEnumerator<KeyValuePair<string, int>>)type.GetMethod(nameof(dictionary.GetEnumerator))!.Invoke(dictionary, parameters: null)!;
		Assert.IsTrue(genericEnumerator.MoveNext());
		Assert.AreEqual(expected: "one", genericEnumerator.Current.Key);

		var interfaceMap = type.GetInterfaceMap(typeof(IEnumerable));
		var nonGenericEnumerator = (IEnumerator)interfaceMap.TargetMethods.Single().Invoke(dictionary, parameters: null)!;
		Assert.IsTrue(nonGenericEnumerator.MoveNext());
		Assert.AreEqual(expected: "one", ((KeyValuePair<string, int>)nonGenericEnumerator.Current).Key);

		AssertIndexerThrows<KeyNotFoundException>(type, dictionary, key: "missing");
	}

	private static void AssertIndexerThrows<TException>(Type type, object dictionary, object? key) where TException : Exception
	{
		try
		{
			_ = type.GetProperty("Item")!.GetValue(dictionary, [key]);
			Assert.Fail("A missing key did not throw.");
		}
		catch (TargetInvocationException exception)
		{
			Assert.AreEqual(typeof(TException), exception.InnerException?.GetType());
		}
	}

	[TestMethod]
	public void ExtCollectionSupportsGroupedValuesRemoveTakeAndEnumeration()
	{
		var collection = new ExtCollection<string, string>(StringComparer.OrdinalIgnoreCase, StringComparer.OrdinalIgnoreCase)
						 {
							 { "group", "one" },
							 { "GROUP", "two" },
							 { "other", "three" }
						 };

		Assert.AreEqual(expected: 3, collection.Count);
		CollectionAssert.AreEquivalent(new[] { "group=one", "group=two", "other=three" }, collection.Select(pair => $"{pair.Item1}={pair.Item2}").ToArray());
		var interfaceMap = collection.GetType().GetInterfaceMap(typeof(IEnumerable));
		var nonGenericEnumerator = (IEnumerator)interfaceMap.TargetMethods.Single().Invoke(collection, parameters: null)!;
		Assert.IsTrue(nonGenericEnumerator.MoveNext());
		Assert.IsInstanceOfType<ValueTuple<string, string>>(nonGenericEnumerator.Current);

		Assert.IsTrue(collection.Remove(value1: "group", value2: "TWO"));
		Assert.AreEqual(expected: 2, collection.Count);
		Assert.IsFalse(collection.Remove(value1: "group", value2: "missing"));

		Assert.IsTrue(collection.TryRemoveGroup(value: "GROUP", out var groupValues));
		CollectionAssert.AreEqual(new[] { "one" }, groupValues!.ToArray());
		Assert.AreEqual(expected: 1, collection.Count);
		Assert.IsFalse(collection.TryRemoveGroup(value: "missing", out _));

		Assert.IsTrue(collection.TryTake(out var key, out var value));
		Assert.AreEqual(expected: "other", key);
		Assert.AreEqual(expected: "three", value);
		Assert.AreEqual(expected: 0, collection.Count);
		Assert.IsFalse(collection.TryTake(out _, out _));
	}

	[TestMethod]
	public void ExtCollectionTakesGroupedValuesAndRemovesFromLargerGroup()
	{
		var collection = new ExtCollection<int, string>
						 {
							 { 1, "one" },
							 { 1, "two" },
							 { 1, "three" }
						 };

		Assert.IsTrue(collection.Remove(value1: 1, value2: "two"));
		Assert.AreEqual(expected: 2, collection.Count);
		Assert.IsTrue(collection.TryTake(out var firstKey, out var firstValue));
		Assert.AreEqual(expected: 1, firstKey);
		Assert.AreEqual(expected: "one", firstValue);
		Assert.IsTrue(collection.TryTake(out var secondKey, out var secondValue));
		Assert.AreEqual(expected: 1, secondKey);
		Assert.AreEqual(expected: "three", secondValue);
		Assert.IsFalse(collection.TryTake(out _, out _));
	}
}
