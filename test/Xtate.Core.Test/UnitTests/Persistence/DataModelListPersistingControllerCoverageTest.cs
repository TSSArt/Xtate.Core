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

using Xtate.DataTypes;
using Xtate.Persistence.Services;

// ReSharper disable AccessToDisposedClosure

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class DataModelListPersistingControllerCoverageTest
{
	[TestMethod]
	public void RecordsAndRestoresAppendKeySetIndexInsertRemoveLengthMetadataAndReferences()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		var listBucket = root.Nested("list");
		var referencesBucket = root.Nested("references");
		var source = new DataModelList();

		using (var tracker = new DataModelReferenceTracker(referencesBucket))
		using (new DataModelListPersistingController(listBucket, tracker, source))
		{
			source.Add("zero");
			source[key: "name", caseInsensitive: false] = "case-sensitive";
			source[key: "NAME", caseInsensitive: true] = "case-insensitive";
			source[0] = new DataModelList { ["nested"] = "changed" };
			source.Insert(index: 1, new DataModelValue("inserted"));
			source.SetMetadata(new DataModelList { ["root"] = "metadata" });
			source.SetLength(source.Count + 2);
			source.RemoveAt(index: 1);
			source.SetLength(length: 2);
		}

		var restored = new DataModelList();

		using (var tracker = new DataModelReferenceTracker(referencesBucket))
		using (new DataModelListPersistingController(listBucket, tracker, restored))
		{
			Assert.AreEqual(expected: 2, restored.Count);
			Assert.AreEqual(expected: "changed", restored[0].AsList()["nested"].AsString());
			Assert.AreEqual(expected: "case-insensitive", restored[key: "name", caseInsensitive: true].AsString());
			Assert.AreEqual(expected: "metadata", restored.GetMetadata()!["root"].AsString());
		}
	}

	[TestMethod]
	public void RestoreIntoPrefilledListDoesNotDuplicateEntries()
	{
		// A resumed state machine gets its arguments from the persisted arguments and then restores the same list
		// from the data model's log: the replayed Append records must replace the prefilled entries, not add to them.
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		var listBucket = root.Nested("list");
		var referencesBucket = root.Nested("references");

		using (var tracker = new DataModelReferenceTracker(referencesBucket))
		using (new DataModelListPersistingController(listBucket, tracker, CreateArgs())) { }

		for (var resume = 0; resume < 3; resume++)
		{
			var restored = CreateArgs();

			using var tracker = new DataModelReferenceTracker(referencesBucket);
			using var controller = new DataModelListPersistingController(listBucket, tracker, restored);

			Assert.AreEqual(expected: 2, restored.Count);
			Assert.AreEqual(expected: "What is SCXML?", restored["prompt"].AsString());
			Assert.AreEqual(expected: 1, restored.GetMetadata()!.Count);
		}

		static DataModelList CreateArgs()
		{
			var list = new DataModelList { ["prompt"] = "What is SCXML?", ["count"] = 1 };
			list.SetMetadata(new DataModelList { ["__type"] = "obj" });

			return list;
		}
	}

	[TestMethod]
	public void RestoreIntoPrefilledListKeepsNonWritableBaseEntries()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var root = new Bucket(storage);
		var listBucket = root.Nested("list");
		var referencesBucket = root.Nested("references");

		var source = CreateBase();

		using (var tracker = new DataModelReferenceTracker(referencesBucket))
		using (new DataModelListPersistingController(listBucket, tracker, source))
		{
			source["answer"] = "42";
		}

		var restored = CreateBase();

		using (var tracker = new DataModelReferenceTracker(referencesBucket))
		using (new DataModelListPersistingController(listBucket, tracker, restored))
		{
			Assert.AreEqual(expected: 2, restored.Count);
			Assert.AreEqual(expected: "constant", restored["_name"].AsString());
			Assert.AreEqual(expected: "42", restored["answer"].AsString());
		}

		static DataModelList CreateBase()
		{
			var list = new DataModelList();
			list.AddInternal(key: "_name", value: "constant", DataModelAccess.ReadOnly);

			return list;
		}
	}

	[TestMethod]
	public void ConstructorRejectsNullTrackerAndList()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		var bucket = new Bucket(storage);
		using var tracker = new DataModelReferenceTracker(bucket.Nested("references"));

		Assert.ThrowsExactly<ArgumentNullException>([ExcludeFromCodeCoverage]() => new DataModelListPersistingController(bucket, null!, []));
		Assert.ThrowsExactly<ArgumentNullException>([ExcludeFromCodeCoverage]() => new DataModelListPersistingController(bucket, tracker, null!));
	}
}
