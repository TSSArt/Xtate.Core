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

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A property that is set to one object and then to another, while the first object is still referenced elsewhere:
///     the restore must not pour the second object into the first one (it did: the first object was reused as the "base"
///     of the second, so every other reference to it saw the content of the second, and a later reference by a third
///     path failed with "Objects structure mismatch").
/// </summary>
[TestClass]
public class DataModelReassignRestoreTest
{
	private static (DataModelList Restored, DataModelReferenceTracker Tracker, DataModelListPersistingController Controller) Restore(Bucket root, Bucket refs)
	{
		var restored = new DataModelList();
		var tracker = new DataModelReferenceTracker(refs);
		var controller = new DataModelListPersistingController(root, tracker, restored);

		return (restored, tracker, controller);
	}

	[TestMethod]
	public void ReassignedProperty_TheObjectItHadBefore_KeepsItsContent()
	{
		var storage = new InMemoryStorage(false);
		var bucket = new Bucket(storage);

		var list = new DataModelList();
		var tracker = new DataModelReferenceTracker(bucket.Nested("refs"));
		var controller = new DataModelListPersistingController(bucket.Nested("root"), tracker, list);

		var first = new DataModelList { ["k"] = 1 };
		var second = new DataModelList { ["k"] = 2 };

		list["a"] = first;
		list["b"] = first;
		list["a"] = second;

		var (restored, restoredTracker, restoredController) = Restore(bucket.Nested("root"), bucket.Nested("refs"));

		using (restoredTracker)
		using (restoredController)
		{
			Assert.AreEqual(expected: 2, restored["a"].AsList()["k"].AsNumber(), message: "a has the second object");
			Assert.AreEqual(expected: 1, restored["b"].AsList()["k"].AsNumber(), message: "b still has the first one");
			Assert.AreNotSame(restored["a"].AsList(), restored["b"].AsList());
		}

		controller.Dispose();
		tracker.Dispose();
	}

	[TestMethod]
	public void ReassignedProperty_TheSecondObjectSetOnAnotherProperty_IsRestored()
	{
		var storage = new InMemoryStorage(false);
		var bucket = new Bucket(storage);

		var list = new DataModelList();
		var tracker = new DataModelReferenceTracker(bucket.Nested("refs"));
		var controller = new DataModelListPersistingController(bucket.Nested("root"), tracker, list);

		var first = new DataModelList { ["k"] = 1 };
		var second = new DataModelList { ["k"] = 2 };

		var third = new DataModelList { ["k"] = 3 };

		// Restored as written, the second object was mapped onto the first one, and setting it on a property that held a third
		// object failed with "Objects structure mismatch" (the restore of a resumed turn_v1.scxml of the harness).
		list["a"] = first;
		list["a"] = second;
		list["e"] = third;
		list["e"] = second;
		list["d"] = first;

		var (restored, restoredTracker, restoredController) = Restore(bucket.Nested("root"), bucket.Nested("refs"));

		using (restoredTracker)
		using (restoredController)
		{
			Assert.AreEqual(expected: 2, restored["a"].AsList()["k"].AsNumber());
			Assert.AreEqual(expected: 2, restored["e"].AsList()["k"].AsNumber());
			Assert.AreEqual(expected: 1, restored["d"].AsList()["k"].AsNumber());
			Assert.AreSame(restored["a"].AsList(), restored["e"].AsList(), message: "one object, two references");
		}

		controller.Dispose();
		tracker.Dispose();
	}

	/// <summary>
	///     An empty list that is marked as a JSON array (or object) keeps the mark after a restore: <c>[]</c> stays <c>[]</c>.
	///     It
	///     did not: a list got its persisted record only when it had entries, so the mark of an empty list was lost and it
	///     came
	///     back as <c>{}</c> (a resumed harness sent <c>{}</c> where an array of messages was expected).
	/// </summary>
	[TestMethod]
	public void EmptyArray_KeepsItsMetaType()
	{
		var storage = new InMemoryStorage(false);
		var bucket = new Bucket(storage);

		var list = new DataModelList();
		var tracker = new DataModelReferenceTracker(bucket.Nested("refs"));
		var controller = new DataModelListPersistingController(bucket.Nested("root"), tracker, list);

		var emptyArray = new DataModelList();
		emptyArray.SetMetaTypeAsArray();

		var emptyObject = new DataModelList();
		emptyObject.SetMetaTypeAsObject();

		list["array"] = emptyArray;
		list["object"] = emptyObject;

		var (restored, restoredTracker, restoredController) = Restore(bucket.Nested("root"), bucket.Nested("refs"));

		using (restoredTracker)
		using (restoredController)
		{
			Assert.IsTrue(restored["array"].AsList().IsArrayMetaType);
			Assert.IsTrue(restored["object"].AsList().IsObjectMetaType);
		}

		controller.Dispose();
		tracker.Dispose();
	}
}
