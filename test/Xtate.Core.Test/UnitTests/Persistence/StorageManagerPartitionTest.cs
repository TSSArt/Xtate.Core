// Copyright © 2019-2027 Sergii Artemenko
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

using Xtate.Interpreter;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     Where <see cref="StorageManager" /> keeps each kind of storage: what belongs to a state machine in the partition
///     of its tree, an invoked one in a section there, what belongs to the host in the partition of the host. The names
///     are the format of the persisted data.
/// </summary>
[TestClass]
public class StorageManagerPartitionTest
{
	[TestMethod]
	[DataRow(StorageType.StateMachineDefinition, "sm-machine-1", "smd")]
	[DataRow(StorageType.StateMachineContext, "sm-machine-1", "ctx")]
	[DataRow(StorageType.StateMachineIncomingEvents, "sm-machine-1", "evt")]
	[DataRow(StorageType.StateMachineScheduledEvents, "sm-machine-1", "sch")]
	[DataRow(StorageType.StateMachineExternalServices, "sm-machine-1", "inv")]
	[DataRow(StorageType.StateMachineInvokeData, "sm-machine-1", "ivd")]
	[DataRow(StorageType.StateMachineRuntimeData, "sm-machine-1", "rtd")]
	[DataRow(StorageType.HostContext, "host", "ctx")]
	[DataRow(StorageType.HostDirectory, "host", "dir")]
	[DataRow(StorageType.HostSuspendedEvents, "host", "sev")]
	public async Task Factory_InTheScopeOfAStateMachine_OpensTheStorageInItsPartition(StorageType storageType, string partition, string key)
	{
		var storage = Mock.Of<ITransactionalStorage>();
		var provider = new Mock<IStorageProvider>(MockBehavior.Strict);
		provider.Setup(item => item.GetTransactionalStorage(partition, null, key)).Returns(new ValueTask<ITransactionalStorage>(storage));
		var sessionId = SessionId.FromString("machine-1");
		var manager = new StorageManager
					  {
						  StorageProvider = provider.Object, StateMachineSessionId = Mock.Of<IStateMachineSessionId>(item => item.SessionId == sessionId && item.RootSessionId == sessionId),
						  PersistenceOptions = null,
						  StreamStorageFactory = _ => throw new NotSupportedException()
					  };

		Assert.AreSame(storage, await manager.Factory(storageType));

		provider.Verify(item => item.GetTransactionalStorage(partition, null, key), Times.Once);
	}

	[TestMethod]
	[DataRow(StorageType.HostContext, "ctx")]
	[DataRow(StorageType.HostDirectory, "dir")]
	[DataRow(StorageType.HostSuspendedEvents, "sev")]
	public async Task Factory_OutsideTheScopeOfAStateMachine_OpensTheStorageOfTheHost(StorageType storageType, string key)
	{
		var storage = Mock.Of<ITransactionalStorage>();
		var provider = new Mock<IStorageProvider>(MockBehavior.Strict);
		provider.Setup(item => item.GetTransactionalStorage("host", null, key)).Returns(new ValueTask<ITransactionalStorage>(storage));
		var manager = new StorageManager { StorageProvider = provider.Object, StateMachineSessionId = null, PersistenceOptions = null, StreamStorageFactory = _ => throw new NotSupportedException() };

		Assert.AreSame(storage, await manager.Factory(storageType));
	}

	[TestMethod]
	[DataRow(StorageType.StateMachineDefinition)]
	[DataRow(StorageType.StateMachineContext)]
	[DataRow(StorageType.StateMachineIncomingEvents)]
	[DataRow(StorageType.StateMachineScheduledEvents)]
	[DataRow(StorageType.StateMachineExternalServices)]
	[DataRow(StorageType.StateMachineInvokeData)]
	[DataRow(StorageType.StateMachineRuntimeData)]
	public void Factory_OutsideTheScopeOfAStateMachine_RefusesTheStorageOfAStateMachine(StorageType storageType)
	{
		// The strict provider fails the test when any storage is opened.
		var manager = new StorageManager
					  {
						  StorageProvider = new Mock<IStorageProvider>(MockBehavior.Strict).Object, StateMachineSessionId = null, PersistenceOptions = null,
						  StreamStorageFactory = _ => throw new NotSupportedException()
					  };

		Assert.ThrowsExactly<InvalidOperationException>(() => manager.Factory(storageType));
	}

	[TestMethod]
	public async Task StoragesOfTwoStateMachines_AreInDifferentPartitions()
	{
		var provider = new Mock<IStorageProvider>();
		provider.Setup(static item => item.GetTransactionalStorage(It.IsAny<string?>(), null, It.IsAny<string>())).Returns(new ValueTask<ITransactionalStorage>(Mock.Of<ITransactionalStorage>()));

		foreach (var id in new[] { "machine-1", "machine-2" })
		{
			var sessionId = SessionId.FromString(id);
			var manager = new StorageManager
						  {
							  StorageProvider = provider.Object, StateMachineSessionId = Mock.Of<IStateMachineSessionId>(item => item.SessionId == sessionId && item.RootSessionId == sessionId),
							  PersistenceOptions = null, StreamStorageFactory = _ => throw new NotSupportedException()
						  };

			await manager.Factory(StorageType.StateMachineContext);
			await manager.Factory(StorageType.HostContext);
		}

		provider.Verify(static item => item.GetTransactionalStorage("sm-machine-1", null, "ctx"), Times.Once);
		provider.Verify(static item => item.GetTransactionalStorage("sm-machine-2", null, "ctx"), Times.Once);
		provider.Verify(static item => item.GetTransactionalStorage("host", null, "ctx"), Times.Exactly(2));
	}

	/// <summary>An invoked state machine of any depth has a section in the partition of the root, and removes only that.</summary>
	[TestMethod]
	public async Task InvokedStateMachine_HasASectionInThePartitionOfItsRoot()
	{
		var storage = Mock.Of<ITransactionalStorage>();
		var provider = new Mock<IStorageProvider>(MockBehavior.Strict);
		provider.Setup(static item => item.GetTransactionalStorage("sm-root-1", "child-1", "ctx")).Returns(new ValueTask<ITransactionalStorage>(storage));
		provider.Setup(static item => item.RemoveAllTransactionalStorage("sm-root-1", "child-1")).Returns(default(ValueTask));
		var childId = SessionId.FromString("child-1");
		var rootId = SessionId.FromString("root-1");
		var child = Mock.Of<IStateMachineSessionId>(item => item.SessionId == childId && item.RootSessionId == rootId);
		var manager = new StorageManager { StorageProvider = provider.Object, StateMachineSessionId = child, PersistenceOptions = null, StreamStorageFactory = _ => throw new NotSupportedException() };

		Assert.AreSame(storage, await manager.Factory(StorageType.StateMachineContext));

		await manager.RemoveStorage(child);

		provider.Verify(static item => item.RemoveAllTransactionalStorage("sm-root-1", "child-1"), Times.Once);
	}

	[TestMethod]
	public async Task RemoveTree_RemovesThePartitionWhereTheStoragesOfTheRootAre()
	{
		var provider = new Mock<IStorageProvider>(MockBehavior.Strict);
		provider.Setup(static item => item.RemoveAllTransactionalStorage("sm-machine-1", null)).Returns(default(ValueTask));
		provider.Setup(static item => item.GetTransactionalStorage("sm-machine-1", null, "sec")).Returns(new ValueTask<ITransactionalStorage>(Mock.Of<ITransactionalStorage>()));
		var manager = new StorageManager { StorageProvider = provider.Object, StateMachineSessionId = null, PersistenceOptions = null, StreamStorageFactory = _ => throw new NotSupportedException() };

		await manager.GetRootStorage(SessionId.FromString("machine-1"));
		await manager.RemoveTree(SessionId.FromString("machine-1"));

		provider.Verify(static item => item.GetTransactionalStorage("sm-machine-1", null, "sec"), Times.Once);
		provider.Verify(static item => item.RemoveAllTransactionalStorage("sm-machine-1", null), Times.Once);
	}
}
