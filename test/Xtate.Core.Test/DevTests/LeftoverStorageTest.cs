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

using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.StateMachine;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     The storage of a session may hold what an earlier state machine of the same session left (its host stopped
///     before the storage was removed and no longer knows the state machine). A state machine started with that session
///     id is refused, and the leftover is left as it is: the host removes no data it does not know.
/// </summary>
[TestClass]
public class LeftoverStorageTest
{
	private const string Earlier = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="earlier-entered" /></onentry>
								       <transition event="go" target="fin"><log label="earlier-go" /></transition>
								     </state>
								     <final id="fin" />
								   </scxml>
								   """;

	private const string Started = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="started-entered" /></onentry>
								       <transition event="go" target="fin"><log label="started-go" /></transition>
								     </state>
								     <final id="fin" />
								   </scxml>
								   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineStartedOverTheLeftoverOfAnEarlierOne_IsRefused()
	{
		var sessionId = SessionId.FromString("leftover-start");
		var leftover = await LeftoverOfTheEarlierMachine(sessionId);

		await using var host = new PersistedTestHost(leftover);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.Start(Started, sessionId));
		Assert.AreEqual(expected: "", host.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineStartedOverTheLeftoverOfAnEarlierOne_LeavesTheLeftoverAsItIs()
	{
		var sessionId = SessionId.FromString("leftover-kept");
		var leftover = await LeftoverOfTheEarlierMachine(sessionId);
		var partition = "sm-" + sessionId;
		var definition = leftover.Size(partition, key: "smd");
		var context = leftover.Size(partition, key: "ctx");

		await using var host = new PersistedTestHost(leftover);
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.Start(Started, sessionId));

		Assert.AreEqual(definition, leftover.Size(partition, key: "smd"));
		Assert.AreEqual(context, leftover.Size(partition, key: "ctx"));
	}

	/// <summary>
	///     The storage of the session of a state machine that waits in its state, without the record of the host about
	///     it.
	/// </summary>
	private static async Task<CrashStorage> LeftoverOfTheEarlierMachine(SessionId sessionId)
	{
		var storage = new CrashStorage();

		await using var host = new PersistedTestHost(storage);
		await host.Start(Earlier, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 1);

		var leftover = await storage.Copy();
		await leftover.RemoveAllTransactionalStorage(partition: "host", section: null);

		Assert.IsTrue(leftover.Size("sm-" + sessionId, key: "ctx") > 0, message: "The earlier state machine left no context: the test proves nothing.");

		return leftover;
	}
}
