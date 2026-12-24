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

using System.Threading.Channels;
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.Interpreter;
using Xtate.Persistence;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A persisted state machine that is destroyed ends as a destroyed one, also when a suspend of the host is requested
///     before the state machine has seen the destroy: its exit handlers run and nothing of it is kept.
/// </summary>
[TestClass]
public class DestroyDuringSuspendDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onexit><log label="s-exit" /></onexit>
								     </state>
								   </scxml>
								   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineDestroyedBeforeTheSuspendSignal_EndsAsDestroyed()
	{
		var sessionId = SessionId.FromString("destroy-before-suspend-result");
		await using var host = new PersistedTestHost(new CrashStorage());
		var (result, destroy) = await DestroyThenSuspend(host, sessionId);

		await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		await destroy;
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineDestroyedBeforeTheSuspendSignal_RunsItsExitHandlers()
	{
		var sessionId = SessionId.FromString("destroy-before-suspend-exit");
		await using var host = new PersistedTestHost(new CrashStorage());
		var (result, destroy) = await DestroyThenSuspend(host, sessionId);

		await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		await destroy;

		Assert.AreEqual(expected: 1, host.Labels.Count("s-exit"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task MachineDestroyedBeforeTheSuspendSignal_KeepsNothing()
	{
		var sessionId = SessionId.FromString("destroy-before-suspend-storage");
		var storage = new CrashStorage();
		await using var host = new PersistedTestHost(storage);
		var (_, destroy) = await DestroyThenSuspend(host, sessionId);

		await destroy;
		await storage.WaitForRemoval("sm-" + sessionId);
	}

	/// <summary>
	///     The state machine is about to wait for an event when it is destroyed and, after that, the suspend signal is given.
	///     It sees both only when it goes on.
	/// </summary>
	private static async Task<(StateMachineResult Result, Task Destroy)> DestroyThenSuspend(PersistedTestHost host, SessionId sessionId)
	{
		host.States.Hold("Waiting");
		var result = await host.Start(Machine, sessionId);
		await host.States.WaitFor(state: "Waiting", count: 1);

		var dispatcher = await host.GetService<IStateMachineDispatcher>();
		var destroy = dispatcher.Destroy(sessionId).AsTask();

		// The destroy has reached the state machine: its queue takes no event any more.
		await Assert.ThrowsExactlyAsync<ChannelClosedException>(async () => await host.Send(sessionId, name: "late"));

		var suspendControl = await host.GetService<IHostSuspendControl>();
		suspendControl.Suspend();

		host.States.Release();

		return (result, destroy);
	}
}
