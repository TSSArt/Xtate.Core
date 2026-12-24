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

using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.StateMachine;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A persisted state machine that handles the same event again and again is in the same state after each of them:
///     the storage of its context does not grow with the number of events while it stays in memory.
/// </summary>
[TestClass]
public class PersistedContextGrowthDefectTest
{
	private const string Toggle = """
								  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
								    <state id="p" initial="a">
								      <state id="a"><transition event="toggle" target="b" /></state>
								      <state id="b"><transition event="toggle" target="a" /></state>
								    </state>
								  </scxml>
								  """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(120000)]
	public async Task SameEventHandledManyTimes_DoesNotGrowTheStorageOfTheContext()
	{
		var sessionId = SessionId.FromString("context-growth");
		var storage = new CrashStorage();
		await using var host = new PersistedTestHost(storage);
		await host.Start(Toggle, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 1);

		for (var i = 1; i <= 1_000; i++)
		{
			await host.Send(sessionId, name: "toggle");
			await host.States.WaitFor(state: "Waiting", i + 1);
		}

		Assert.IsLessThan(upperBound: 4096, storage.Size("sm-" + sessionId, key: "ctx"));
	}
}
