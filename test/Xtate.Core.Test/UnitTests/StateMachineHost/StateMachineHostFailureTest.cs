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

using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class StateMachineHostFailureTest
{
	[TestMethod]
	[Ignore("StateMachineHost.Start: when an I/O processor host fails to start, the hosts started before it keep running, and nobody gets the host to stop them")]
	public async Task Start_WhenAnIoProcessorHostFails_StopsTheOnesStartedBefore()
	{
		var calls = new List<string>();
		var first = CreateIoProcessorHost(calls, name: "first");
		var second = CreateIoProcessorHost(calls, name: "second", failToStart: true);
		IStateMachineHost host = CreateHost(calls, first.Object, second.Object);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await host.Start());

		CollectionAssert.Contains(calls, "stop-first");
	}

	[TestMethod]
	[Ignore("StateMachineHost.Stop: when an I/O processor host fails to stop, the hosts below it are not stopped and the state machines are not destroyed")]
	public async Task Stop_WhenAnIoProcessorHostFails_StopsTheOthersAndDestroysTheStateMachines()
	{
		var calls = new List<string>();
		var first = CreateIoProcessorHost(calls, name: "first");
		var second = CreateIoProcessorHost(calls, name: "second", failToStop: true);
		IStateMachineHost host = CreateHost(calls, first.Object, second.Object);
		await host.Start();

		try
		{
			await host.Stop();
		}
		catch (InvalidOperationException)
		{
			// The failure itself is reported to the caller; what is checked is what the host leaves running.
		}

		CollectionAssert.Contains(calls, "stop-first");
		CollectionAssert.Contains(calls, "destroy-all");
	}

	private static Xtate.StateMachineHost.Services.StateMachineHost CreateHost(List<string> calls, params IIoProcessorHost[] ioProcessorHosts)
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(static manager => manager.DestroyAll(It.IsAny<Exception?>())).Returns(() => Record(calls, "destroy-all"));

		return new Xtate.StateMachineHost.Services.StateMachineHost
			   {
				   IoProcessorHosts = ToAsyncEnumerable(ioProcessorHosts),
				   StateMachineScopeManager = scopeManager.Object
			   };
	}

	private static Mock<IIoProcessorHost> CreateIoProcessorHost(List<string> calls,
																string name,
																bool failToStart = false,
																bool failToStop = false)
	{
		var host = new Mock<IIoProcessorHost>();
		host.Setup(static value => value.Start()).Returns(() => failToStart ? throw new InvalidOperationException("start failed") : Record(calls, "start-" + name));
		host.Setup(static value => value.Stop()).Returns(() => failToStop ? throw new InvalidOperationException("stop failed") : Record(calls, "stop-" + name));

		return host;
	}

	private static ValueTask Record(List<string> calls, string value)
	{
		calls.Add(value);

		return ValueTask.CompletedTask;
	}

	private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(params T[] items)
	{
		foreach (var item in items)
		{
			yield return item;

			await Task.Yield();
		}
	}
}
