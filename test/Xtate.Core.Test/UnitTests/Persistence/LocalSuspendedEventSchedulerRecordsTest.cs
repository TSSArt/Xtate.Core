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
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     The records of <see cref="LocalSuspendedEventScheduler" />: a kept event that is dropped or not sent is told
///     with its session.
/// </summary>
[TestClass]
public class LocalSuspendedEventSchedulerRecordsTest
{
	private const int SendFailedEventId = 15101;

	private const int MachineUnknownEventId = 15103;

	private static readonly SessionId Session = SessionId.FromString("kept-machine");

	private static readonly SendId Send = SendId.FromString("kept-send");

	private readonly SchedulerClock _clock = new();

	private readonly Mock<IOnDemandStateMachineScopeManager> _scopeManager = new();

	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	[TestMethod]
#if NETFRAMEWORK
	[Ignore("LocalSuspendedEventScheduler.Init enumerates _keptEvents while SendInTime removes a due event from it: InvalidOperationException on .NET Framework, where a removal ends the enumeration")]
#endif
	public async Task DueEventOfAMachineTheDirectoryDoesNotKnow_IsLoggedAsAWarningWithItsSessionAndSendId()
	{
		await Keep();

		var recorder = new LogRecorder<LocalSuspendedEventScheduler>();

		await Start(Mock.Of<IStateMachineDirectory>(), recorder, () => recorder.WaitFor(MachineUnknownEventId));

		var record = recorder.Records.Single(r => r.Level is Level.Warning or Level.Error);
		Assert.AreEqual(Level.Warning, record.Level);
		Assert.AreEqual(MachineUnknownEventId, record.EventId);
		Assert.Contains(substring: "kept-machine", record.Message);
		Assert.Contains(substring: "kept-send", record.Message);
	}

	[TestMethod]
	public async Task DueEventThatCannotBeSent_IsLoggedAsAnErrorWithItsSessionAndSendId()
	{
		await Keep();

		_scopeManager.Setup(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()))
					 .Throws(new InvalidOperationException("The machine cannot take the event."));

		var recorder = new LogRecorder<LocalSuspendedEventScheduler>();
		var directory = Mock.Of<IStateMachineDirectory>(d => d.FindRoot(Session) == new ValueTask<SessionId?>(Session));

		await Start(directory, recorder, () => recorder.WaitFor(SendFailedEventId));

		var record = recorder.Records.Single(r => r.Level is Level.Warning or Level.Error);
		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(SendFailedEventId, record.EventId);
		Assert.Contains(substring: "kept-machine", record.Message);
		Assert.Contains(substring: "kept-send", record.Message);
		Assert.IsInstanceOfType<InvalidOperationException>(record.Entity);
	}

	/// <summary>The event is kept by a host that stops, and its time comes while no host runs.</summary>
	private async Task Keep()
	{
		await using (var storage = await Open())
		{
			using var scheduler = NewScheduler(storage, Mock.Of<IStateMachineDirectory>(), new LogRecorder<LocalSuspendedEventScheduler>());

			await scheduler.InitializeAsync();
			await scheduler.TakeOver(Session, [CreateEvent()]);
		}

		_clock.Advance(TimeSpan.FromMinutes(2));
	}

	private async Task Start(IStateMachineDirectory directory, LogRecorder<LocalSuspendedEventScheduler> recorder, Func<Task> waitForRecord)
	{
		await using var storage = await Open();

		using var scheduler = NewScheduler(storage, directory, recorder);

		await scheduler.InitializeAsync();

		await waitForRecord();
	}

	private LocalSuspendedEventScheduler NewScheduler(ITransactionalStorage storage, IStateMachineDirectory directory, ILogger<LocalSuspendedEventScheduler> logger) =>
		new()
		{
			Storage = storage,
			HostSuspendSignal = new SuspendSignal(),
			StateMachineDirectory = directory,
			ScopeManager = () => new ValueTask<IOnDemandStateMachineScopeManager>(_scopeManager.Object),
			TimeProvider = _clock,
			TaskMonitor = Mock.Of<ITaskMonitor>(),
			Logger = logger
		};

	private PersistedScheduledEvent CreateEvent()
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.DelayMs).Returns(60_000);
		routerEvent.SetupGet(static e => e.OriginType).Returns(new FullUri("urn:local-scheduler"));
		routerEvent.SetupGet(static e => e.SendId).Returns(Send);
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(Session);
		routerEvent.SetupGet(static e => e.Target).Returns(new FullUri("urn:target"));

		return new PersistedScheduledEvent(routerEvent.Object, _clock.GetUtcNow());
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", key: "sev");
}
