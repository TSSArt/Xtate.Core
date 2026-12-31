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
///     The storage of the context of a state machine holds the state of the state machine, not its history: its size
///     does not grow with the number of changes while the state machine stays in memory.
/// </summary>
[TestClass]
public class StateMachinePersistedContextGrowthDefectTest
{
	private const string Partition = "p";

	private const string StorageKey = "ctx";

	[TestMethod]
	[Timeout(120000)]
	public async Task VariableOverwrittenManyTimes_DoesNotGrowTheStorage()
	{
		var storageProvider = new CrashStorage();
		var context = CreateContext(await storageProvider.GetTransactionalStorage(Partition, section: null, StorageKey));
		await context.InitializeAsync();

		for (var i = 1; i <= 10_000; i++)
		{
			context.DataModel["counter"] = i;
		}

		await context.CheckPoint(level: 0);
		await context.Shrink();

		Assert.IsLessThan(upperBound: 1024, storageProvider.Size(Partition, StorageKey));
	}

	[TestMethod]
	[Timeout(120000)]
	public async Task ElementOfANestedListOverwrittenManyTimes_DoesNotGrowTheStorage()
	{
		var storageProvider = new CrashStorage();
		var context = CreateContext(await storageProvider.GetTransactionalStorage(Partition, section: null, StorageKey));
		await context.InitializeAsync();
		var nested = new DataModelList { ["value"] = 0 };
		context.DataModel["nested"] = nested;

		for (var i = 1; i <= 10_000; i++)
		{
			nested["value"] = i;
		}

		await context.CheckPoint(level: 0);
		await context.Shrink();

		Assert.IsLessThan(upperBound: 1024, storageProvider.Size(Partition, StorageKey));
	}

	private static StateMachinePersistedContext CreateContext(ITransactionalStorage storage) =>
		new()
		{
			CaseSensitivity = Mock.Of<ICaseSensitivity>(static value => value.CaseInsensitive),
			StateMachine = Mock.Of<IStateMachine>(static value => value.Name == "persisted-machine"),
			IoProcessors = [],
			XDataModelProperties = [],
			StateMachineSessionId = Mock.Of<IStateMachineSessionId>(static value => value.SessionId == SessionId.FromString("persisted-session")),
			InterpreterModel = Mock.Of<IInterpreterModel>(static value => value.EntityMap == Mock.Of<IEntityMap>()),
			Storage = storage,
			EventQueue = new PersistedEventQueue(new MemoryTransactionalStorage()) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() }
		};
}
