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

using System.Threading;
using Xtate.Core.Test.DevTests;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class LocalSuspendedEventSchedulerTest
{
	private static readonly SessionId Session = SessionId.FromString("machine");

	private static readonly SendId First = SendId.FromString("first");

	private static readonly SendId Second = SendId.FromString("second");

	private readonly SchedulerClock _clock = new();

	private readonly Mock<IOnDemandStateMachineScopeManager> _scopeManager = new();

	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	[TestMethod]
	public async Task EventKeptAfterTheLogWasCompacted_IsCancelledByItsSend()
	{
		await Stay(scheduler => scheduler.TakeOver(Session, [CreateEvent(First), CreateEvent(Second)]));
		await Stay(scheduler => scheduler.CancelEvent(Session, First));

		// The host starts: only the second event is kept, and its record is numbered anew.
		await Stay(scheduler => scheduler.CancelEvent(Session, Second));

		// The host starts again: no event is kept.
		await Stay(static _ => default);

		Assert.AreEqual(expected: 0, await CountRecords());
	}

	[TestMethod]
	public async Task HostSuspendedAfterTheSchedulerWasDisposed_IsNotHinderedByIt()
	{
		var hostSignal = new SuspendSignal();

		await Stay(static _ => default, hostSignal);

		hostSignal.Suspend();

		Assert.IsTrue(hostSignal.IsSuspendRequested);
	}

	[TestMethod]
	public async Task HostSuspendedBeforeTheSchedulerStarts_SendsNoKeptEventAndKeepsIt()
	{
		await Stay(scheduler => scheduler.TakeOver(Session, [CreateEvent(First)]));

		// The time of the event has come while the host was down.
		_clock.Advance(TimeSpan.FromMinutes(2));

		var hostSignal = new SuspendSignal();
		hostSignal.Suspend();

		await Stay(static _ => default, hostSignal);

		_scopeManager.Verify(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()), Times.Never);
		Assert.AreEqual(expected: 1, await CountRecords());
	}

	private async Task Stay(Func<LocalSuspendedEventScheduler, ValueTask> action, SuspendSignal? hostSignal = null)
	{
		await using var storage = await Open();

		using var scheduler = new LocalSuspendedEventScheduler
							  {
								  Storage = storage,
								  HostSuspendSignal = hostSignal ?? new SuspendSignal(),
								  StateMachineDirectory = Mock.Of<IStateMachineDirectory>(directory => directory.FindRoot(Session) == new ValueTask<SessionId?>(Session)),
								  ScopeManager = () => new ValueTask<IOnDemandStateMachineScopeManager>(_scopeManager.Object),
								  TimeProvider = _clock,
								  TaskMonitor = Mock.Of<ITaskMonitor>(),
								  Logger = Mock.Of<ILogger<LocalSuspendedEventScheduler>>()
							  };

		await scheduler.InitializeAsync();

		await action(scheduler);
	}

	private async Task<int> CountRecords()
	{
		await using var storage = await Open();

		return new RecordLog(storage).Read().Count();
	}

	private PersistedScheduledEvent CreateEvent(SendId sendId, int delayMs = 60_000)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(e => e.DelayMs).Returns(delayMs);
		routerEvent.SetupGet(static e => e.OriginType).Returns(new FullUri("urn:local-scheduler"));
		routerEvent.SetupGet(e => e.SendId).Returns(sendId);
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(Session);
		routerEvent.SetupGet(static e => e.Target).Returns(new FullUri("urn:target"));

		return new PersistedScheduledEvent(routerEvent.Object, _clock.GetUtcNow());
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", key: "sev");
}
