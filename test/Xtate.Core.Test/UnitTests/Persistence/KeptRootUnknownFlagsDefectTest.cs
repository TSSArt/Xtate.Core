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

using Xtate.Core.Test.DevTests;
using Xtate.IoC.Options;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     The permissions a root keeps are read back as they were written. <see cref="KeptRoot.Restore" /> takes any
///     stored number as permissions: bits that are no permission are granted with it. Fail closed: such a value gives
///     nothing kept, or only the permissions that exist.
/// </summary>
[TestClass]
public class KeptRootUnknownFlagsDefectTest
{
	/// <summary>Every permission that exists today: the bits 0x01 to 0x80.</summary>
	private const int KnownPermissions = 0x0000_00FF;

	[TestMethod]
	public async Task RestoredNetworkServiceContextPreservesOnlyTheRequestedChildPermissions()
	{
		const SecurityPermissions allowed = SecurityPermissions.RunIoBoundTasks | SecurityPermissions.InvokeNetworkServices;
		var parent = SecurityContext.Create(allowed | SecurityPermissions.StartStateMachines);
		var child = parent.CreateForStartedStateMachine(SecurityContext.Standard);

		Assert.AreEqual(allowed, child.Permissions);
		var restored = await KeepAndRestore(sessionId: "network-service-child", (int)child.Permissions);

		Assert.IsNotNull(restored);
		Assert.AreEqual(allowed, restored.Permissions);
		Assert.IsFalse(restored.IsGranted(SecurityPermissions.LoadExternalResources));
		Assert.IsFalse(restored.IsGranted(SecurityPermissions.StartStateMachines));
	}

	[TestMethod]
	public async Task StoredValueWithABitThatIsNoPermission_DoesNotGrantThatBit()
	{
		var restored = await KeepAndRestore(sessionId: "unknown-permission-bit", stored: 0x0000_0101);

		Assert.IsTrue(
			restored is null || ((int)restored.Permissions & ~KnownPermissions) == 0,
			$"A bit that is no permission is restored. Permissions: 0x{(int)(restored?.Permissions ?? SecurityPermissions.None):X8}");
	}

	[TestMethod]
	public async Task StoredValueWithEveryBitSet_IsNotFullAccess()
	{
		var restored = await KeepAndRestore(sessionId: "every-permission-bit", stored: -1);

		Assert.IsTrue(
			restored is null || ((int)restored.Permissions & ~KnownPermissions) == 0,
			$"Bits that are no permission are restored. Permissions: 0x{(int)(restored?.Permissions ?? SecurityPermissions.None):X8}");
	}

	private static async Task<SecurityContext?> KeepAndRestore(string sessionId, int stored)
	{
		var storageManager = new StorageManager
							 {
								 StorageProvider = new StateMachinePersistenceTest.TestStorage(), StateMachineSessionId = null, PersistenceOptions = null,
								 StreamStorageFactory = _ => throw new NotSupportedException()
							 };
		var options = new StateMachineOptions.StateMachineOptions();
		var keptRoot = new KeptRoot { StorageManager = storageManager, HostOptions = Mock.Of<IOptions<StateMachineOptions.StateMachineOptions>>(host => host.Value == options) };
		var session = SessionId.FromString(sessionId);

		await keptRoot.Keep(session, SecurityContext.Create((SecurityPermissions)stored), options);

		return await keptRoot.Restore(new ResumedStateMachine(session));
	}
}
