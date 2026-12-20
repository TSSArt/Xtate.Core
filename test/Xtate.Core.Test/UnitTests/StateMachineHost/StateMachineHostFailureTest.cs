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

using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class StateMachineHostFailureTest
{
	private const int StartFailedEventId = 14701;

	private const int HostStartedEventId = 14702;

	private const int StartedEventId = 14703;

	private const int StoppingEventId = 14704;

	private const int StopFailedEventId = 14705;

	private const int StoppedEventId = 14706;

	private const int StateMachinesNotStartedEventId = 14707;

	[TestMethod]
	public async Task PersistedHost_ResumesItsStateMachinesAfterItsIoProcessorHostsStarted()
	{
		var calls = new List<string>();
		IStateMachineHost host = CreatePersistedHost(calls, log: null, failToResume: false, CreateIoProcessorHost(calls, name: "first").Object);

		await host.Start();

		CollectionAssert.AreEqual(new[] { "start-first", "resume-all" }, calls);
	}

	[TestMethod]
	public async Task Start_WhenTheStateMachinesFailToStart_StopsTheIoProcessorHostsAndRecordsAnError()
	{
		var log = new RecordingLog();
		var calls = new List<string>();
		IStateMachineHost host = CreatePersistedHost(calls, log, failToResume: true, CreateIoProcessorHost(calls, name: "first").Object);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await host.Start());

		CollectionAssert.AreEqual(new[] { "start-first", "stop-first" }, calls);
		var entry = log.Entries.Single(static entry => entry.EventId == StateMachinesNotStartedEventId);
		Assert.AreEqual(Level.Error, entry.Level);
		Assert.AreEqual(expected: "InvalidOperationException", entry.ExceptionType);
	}

	[TestMethod]
	public async Task Start_WhenAnIoProcessorHostFails_StopsTheOnesStartedBefore()
	{
		var calls = new List<string>();
		var first = CreateIoProcessorHost(calls, name: "first");
		var second = CreateIoProcessorHost(calls, name: "second", failToStart: true);
		IStateMachineHost host = CreateHost(calls, first.Object, second.Object);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await host.Start());

		CollectionAssert.Contains(calls, element: "stop-first");
	}

	[TestMethod]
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

		CollectionAssert.Contains(calls, element: "stop-first");
		CollectionAssert.Contains(calls, element: "destroy-all");
	}

	[TestMethod]
	public async Task StartAndStop_AreRecordedAndAFailureNamesItsHost()
	{
		var log = new RecordingLog();
		var calls = new List<string>();
		var first = CreateIoProcessorHost(calls, name: "first");
		var second = CreateIoProcessorHost(calls, name: "second", failToStop: true);
		IStateMachineHost host = CreateHost(calls, log, first.Object, second.Object);

		await host.Start();
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await host.Stop());

		Assert.AreEqual(Level.Info, log.Entries.Single(static entry => entry.EventId == StartedEventId).Level);
		Assert.AreEqual(Level.Info, log.Entries.Single(static entry => entry.EventId == StoppingEventId).Level);
		Assert.AreEqual(Level.Info, log.Entries.Single(static entry => entry.EventId == StoppedEventId).Level);
		Assert.HasCount(expected: 2, log.Entries.Where(static entry => entry.EventId == HostStartedEventId));

		var stopFailed = log.Entries.Single(static entry => entry.EventId == StopFailedEventId);

		Assert.AreEqual(Level.Error, stopFailed.Level);
		Assert.AreEqual(expected: "InvalidOperationException", stopFailed.ExceptionType);
		Assert.Contains(substring: "Host: [IIoProcessorHostProxy", stopFailed.Message!);
	}

	[TestMethod]
	public async Task Start_WhenAnIoProcessorHostFails_RecordsAnErrorWithTheHost()
	{
		var log = new RecordingLog();
		var calls = new List<string>();
		IStateMachineHost host = CreateHost(calls, log, CreateIoProcessorHost(calls, name: "only", failToStart: true).Object);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await host.Start());

		var entry = log.Entries.Single(static entry => entry.EventId == StartFailedEventId);

		Assert.AreEqual(Level.Error, entry.Level);
		Assert.AreEqual(expected: "InvalidOperationException", entry.ExceptionType);
	}

	private static Xtate.StateMachineHost.Services.StateMachineHost CreateHost(List<string> calls, params IIoProcessorHost[] ioProcessorHosts) => CreateHost(calls, log: null, ioProcessorHosts);

	private static Xtate.StateMachineHost.Services.StateMachineHost CreateHost(List<string> calls, RecordingLog? log, params IIoProcessorHost[] ioProcessorHosts)
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(static manager => manager.DestroyAll(It.IsAny<Exception?>())).Returns(() => Record(calls, value: "destroy-all"));

		return new Xtate.StateMachineHost.Services.StateMachineHost
			   {
				   LoggerBase = log?.CreateLogger<Xtate.StateMachineHost.Services.StateMachineHost>() ?? Mock.Of<ILogger<Xtate.StateMachineHost.Services.StateMachineHost>>(),
				   IoProcessorHosts = ToAsyncEnumerable(ioProcessorHosts),
				   StateMachineScopeManager = scopeManager.Object
			   };
	}

	private static PersistedStateMachineHost CreatePersistedHost(List<string> calls,
																 RecordingLog? log,
																 bool failToResume,
																 params IIoProcessorHost[] ioProcessorHosts)
	{
		var scopeManager = new Mock<IPersistedStateMachineScopeManager>();
		scopeManager.Setup(static manager => manager.ResumeAll()).Returns(() => failToResume ? throw new InvalidOperationException("resume failed") : Record(calls, value: "resume-all"));

		return new PersistedStateMachineHost
			   {
				   LoggerBase = log?.CreateLogger<Xtate.StateMachineHost.Services.StateMachineHost>() ?? Mock.Of<ILogger<Xtate.StateMachineHost.Services.StateMachineHost>>(),
				   IoProcessorHosts = ToAsyncEnumerable(ioProcessorHosts),
				   StateMachineScopeManager = scopeManager.Object,
				   ScopeManager = scopeManager.Object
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
