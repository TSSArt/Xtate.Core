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

using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     Objects of the data model may reference each other in a cycle. The context of a state machine that is opened
///     over the storage again holds the same cycle.
/// </summary>
[TestClass]
public class StateMachinePersistedContextCycleDefectTest
{
	private const string Partition = "p";

	private const string StorageKey = "ctx";

	[TestMethod]
	public async Task ObjectsThatReferenceEachOther_AreRestoredAsACycle()
	{
		var storageProvider = new CrashStorage();
		var context = await OpenContext(storageProvider);

		var parent = new DataModelList { ["name"] = "parent" };
		var child = new DataModelList { ["name"] = "child" };
		context.DataModel["parent"] = parent;
		parent["child"] = child;
		child["parent"] = parent;

		await context.CheckPoint(level: 0);
		await context.Shrink();
		var reopened = await OpenContext(await storageProvider.Copy());

		var restoredParent = reopened.DataModel["parent"].AsList();
		var restoredChild = restoredParent["child"].AsList();
		Assert.AreEqual(expected: "parent", restoredParent["name"].AsString());
		Assert.AreEqual(expected: "child", restoredChild["name"].AsString());
		Assert.AreSame(restoredParent, restoredChild["parent"].AsList());
	}

	[TestMethod]
	public async Task ObjectThatReferencesItself_IsRestoredAsItself()
	{
		var storageProvider = new CrashStorage();
		var context = await OpenContext(storageProvider);

		var list = new DataModelList { ["name"] = "list" };
		context.DataModel["list"] = list;
		list["self"] = list;

		await context.CheckPoint(level: 0);
		await context.Shrink();
		var reopened = await OpenContext(await storageProvider.Copy());

		var restored = reopened.DataModel["list"].AsList();
		Assert.AreEqual(expected: "list", restored["name"].AsString());
		Assert.AreSame(restored, restored["self"].AsList());
	}

	private static async Task<StateMachinePersistedContext> OpenContext(IStorageProvider storageProvider)
	{
		var context = new StateMachinePersistedContext
					  {
						  CaseSensitivity = Mock.Of<ICaseSensitivity>(static value => value.CaseInsensitive),
						  StateMachine = Mock.Of<IStateMachine>(static value => value.Name == "persisted-machine"),
						  IoProcessors = [],
						  XDataModelProperties = [],
						  StateMachineSessionId = Mock.Of<IStateMachineSessionId>(static value => value.SessionId == SessionId.FromString("persisted-session")),
						  InterpreterModel = Mock.Of<IInterpreterModel>(static value => value.EntityMap == Mock.Of<IEntityMap>()),
						  Storage = await storageProvider.GetTransactionalStorage(Partition, section: null, StorageKey),
						  EventQueue = new PersistedEventQueue(new MemoryTransactionalStorage()) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() }
					  };

		await context.InitializeAsync();

		return context;
	}
}
