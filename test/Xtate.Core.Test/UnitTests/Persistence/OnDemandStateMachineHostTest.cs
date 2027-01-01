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

using System.Threading;
using System.Threading.Channels;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     What <see cref="OnDemandStateMachineHost" /> does once it has started: it resumes the trees that did not finish
///     their work and gives the due events back to their state machines.
/// </summary>
[TestClass]
public class OnDemandStateMachineHostTest
{
	private const int SendFailedEventId = 15652;

	private const int MachineUnknownEventId = 15653;

	private const int SentNotRemovedEventId = 15655;

	private const int InAnotherHostEventId = 15656;

	private const int ReadFailedEventId = 15657;

	private static readonly SessionId Session = SessionId.FromString("kept-machine");

	private static readonly SendId Send = SendId.FromString("kept-send");

	private readonly SchedulerClock _clock = new();

	private readonly Channel<DueEvent> _dueEvents = Channel.CreateUnbounded<DueEvent>();

	private readonly Mock<IIoProcessorHost> _ioProcessorHost = new();

	private readonly LogRecorder<OnDemandStateMachineHost> _recorder = new();

	private readonly Mock<ISuspendedEventScheduler> _scheduler = new();

	private readonly Mock<IOnDemandStateMachineScopeManager> _scopeManager = new();

	private readonly List<Task> _started = [];

	private readonly SuspendSignal _suspendSignal = new();

	public OnDemandStateMachineHostTest()
	{
		_scopeManager.Setup(static manager => manager.ReturnDueEvent(Session, It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
		_scheduler.Setup(static scheduler => scheduler.ReadDueEvents()).Returns(() => _dueEvents.Reader.ReadAllAsync());
	}

	[TestMethod]
	public async Task DueEvent_IsReturnedToItsStateMachineAndThenCompleted()
	{
		var dueEvent = CreateDueEvent(CancellationToken.None);
		var steps = new List<string>();

		_scopeManager.Setup(manager => manager.ReturnDueEvent(Session, dueEvent.Event, It.IsAny<CancellationToken>())).Callback(() => steps.Add("returned")).ReturnsAsync(true);
		_scheduler.Setup(scheduler => scheduler.CompleteEvent(dueEvent)).Callback(() => steps.Add("completed"));

		await Run(dueEvent);

		Assert.AreSequenceEqual(["returned", "completed"], steps);
	}

	[TestMethod]
	public async Task DueEventRefusedByItsStateMachine_IsReturnedAgainAfterASecond()
	{
		var dueEvent = CreateDueEvent(CancellationToken.None);
		var refused = false;

		_scopeManager.Setup(manager => manager.ReturnDueEvent(Session, dueEvent.Event, It.IsAny<CancellationToken>()))
					 .Callback(() =>
							   {
								   if (!refused)
								   {
									   refused = true;

									   throw new EventRefusedException("Not in memory.");
								   }
							   })
					 .ReturnsAsync(true);

		var run = Run(dueEvent);

		Assert.IsFalse(run.IsCompleted);

		await _clock.AdvanceUntil(run, TimeSpan.FromSeconds(1));

		_scheduler.Verify(scheduler => scheduler.CompleteEvent(dueEvent), Times.Once);
	}

	[TestMethod]
	public async Task DueEventThatIsCancelled_IsNeitherReturnedNorCompletedNorReported()
	{
		await Run(CreateDueEvent(new CancellationToken(canceled: true)));

		VerifyReturned(Times.Never());
		_scheduler.Verify(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>()), Times.Never);
		Assert.IsEmpty(_recorder.Records);
	}

	[TestMethod]
	public async Task DueEventOfAMachineTheDirectoryDoesNotKnow_IsCompletedAndLoggedAsAWarningWithItsSessionAndSendId()
	{
		var dueEvent = CreateDueEvent(CancellationToken.None);

		_scopeManager.Setup(manager => manager.ReturnDueEvent(Session, dueEvent.Event, It.IsAny<CancellationToken>())).ReturnsAsync(false);

		await Run(dueEvent);

		_scheduler.Verify(scheduler => scheduler.CompleteEvent(dueEvent), Times.Once);
		AssertOneRecord(Level.Warning, MachineUnknownEventId);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task DueEventThatCannotBeSent_StaysKeptIsLoggedAsAnErrorAndIsSentAgainAfterAMinute()
	{
		var dueEvent = CreateDueEvent(CancellationToken.None);

		_scopeManager.SetupSequence(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()))
					 .Throws(new InvalidOperationException("The machine cannot take the event."))
					 .ReturnsAsync(true);

		var run = Run(dueEvent);

		_scheduler.Verify(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>()), Times.Never);
		AssertOneRecord(Level.Error, SendFailedEventId);
		Assert.IsInstanceOfType<InvalidOperationException>(_recorder.Records.Single().Entity);

		_clock.Advance(TimeSpan.FromSeconds(59));
		VerifyReturned(Times.Once());

		_clock.Advance(TimeSpan.FromSeconds(1));
		await run;

		VerifyReturned(Times.Exactly(2));
		_scheduler.Verify(scheduler => scheduler.CompleteEvent(dueEvent), Times.Once);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task DueEventsThatCannotBeRead_AreAnErrorAndAreReadAgainAfterASecond()
	{
		_scheduler.SetupSequence(static scheduler => scheduler.ReadDueEvents()).Throws(new InvalidOperationException("The scheduler fails.")).Returns(_dueEvents.Reader.ReadAllAsync());

		var run = Run(CreateDueEvent(CancellationToken.None));

		VerifyReturned(Times.Never());
		Assert.AreEqual((Level.Error, ReadFailedEventId), (_recorder.Records.Single().Level, _recorder.Records.Single().EventId));

		_clock.Advance(TimeSpan.FromSeconds(1));
		await run;

		VerifyReturned(Times.Once());
	}

	/// <summary>A shared scheduler goes on giving events: the host that is suspended takes none, and sends none it has.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task HostThatIsSuspended_NeitherReadsNorSendsDueEvents()
	{
		_scopeManager.Setup(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()))
					 .Throws(new EventRefusedException("Not in memory."));
		_dueEvents.Writer.TryWrite(CreateDueEvent(CancellationToken.None));

		IStateMachineHost host = CreateHost();

		await host.Start();
		VerifyReturned(Times.Once());

		_suspendSignal.Suspend();
		_dueEvents.Writer.TryWrite(CreateDueEvent(CancellationToken.None));
		await WhenAllEnded();

		VerifyReturned(Times.Once());
		Assert.AreEqual(expected: 0, _clock.PendingTimers);
	}

	/// <summary>The tree went to another host after the event was given to this one: that host sends the event.</summary>
	[TestMethod]
	public async Task DueEventWhoseMachineIsInAnotherHost_IsLeftToThatHostAndIsNoProblem()
	{
		_scopeManager.Setup(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()))
					 .Throws(new StateMachineInAnotherHostException("In another host."));

		await Run(CreateDueEvent(CancellationToken.None));

		_scheduler.Verify(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>()), Times.Never);
		AssertOneRecord(Level.Info, InAnotherHostEventId);
	}

	[TestMethod]
	public async Task SentEventWhoseRemovalIsNotWritten_IsLoggedAsAWarningWithItsSessionAndSendId()
	{
		_scheduler.Setup(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>())).Throws(new InvalidOperationException("The storage fails."));

		await Run(CreateDueEvent(CancellationToken.None));

		VerifyReturned(Times.Once());
		AssertOneRecord(Level.Warning, SentNotRemovedEventId);
	}

	/// <summary>A host that did not start may be started again, as when the port of its I/O processor was busy.</summary>
	[TestMethod]
	public async Task HostThatStartsAtTheSecondTry_ResumesAndSendsOnce()
	{
		_ioProcessorHost.SetupSequence(static ioProcessorHost => ioProcessorHost.Start()).Throws(new InvalidOperationException("The port is busy.")).Returns(default(ValueTask));
		_dueEvents.Writer.TryWrite(CreateDueEvent(CancellationToken.None));
		_dueEvents.Writer.Complete();

		IStateMachineHost host = CreateHost();

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.Start().AsTask());

		Assert.IsEmpty(_started);

		await host.Start();
		await WhenAllEnded();

		_scopeManager.Verify(static manager => manager.ResumeAll(), Times.Once);
		VerifyReturned(Times.Once());
	}

	[TestMethod]
	public async Task EventThatIsDueAfterTheHostStopped_IsNotReturned()
	{
		IStateMachineHost host = CreateHost();

		await host.Start();
		await host.Stop();

		_dueEvents.Writer.TryWrite(CreateDueEvent(CancellationToken.None));
		_dueEvents.Writer.Complete();
		await WhenAllEnded();

		VerifyReturned(Times.Never());
	}

	[TestMethod]
	public async Task EventRefusedBeforeTheHostStopped_IsNotReturnedAgainAndStaysKept()
	{
		_scopeManager.Setup(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()))
					 .Throws(new EventRefusedException("Not in memory."));
		_dueEvents.Writer.TryWrite(CreateDueEvent(CancellationToken.None));

		IStateMachineHost host = CreateHost();

		await host.Start();

		VerifyReturned(Times.Once());

		await host.Stop();
		await WhenAllEnded();

		VerifyReturned(Times.Once());
		_scheduler.Verify(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>()), Times.Never);
		Assert.IsEmpty(_recorder.Records.Where(static record => record.Level is Level.Error or Level.Warning));
	}

	/// <summary>Starts the host with these events due, and waits until it is done with them.</summary>
	private async Task Run(params DueEvent[] dueEvents)
	{
		foreach (var dueEvent in dueEvents)
		{
			_dueEvents.Writer.TryWrite(dueEvent);
		}

		_dueEvents.Writer.Complete();

		IStateMachineHost host = CreateHost();

		await host.Start();
		await WhenAllEnded();
	}

	/// <summary>Work that has started may start more.</summary>
	private async Task WhenAllEnded()
	{
		for (var i = 0; i < Count(); i++)
		{
			await At(i);
		}

		return;

		int Count()
		{
			lock (_started)
			{
				return _started.Count;
			}
		}

		Task At(int index)
		{
			lock (_started)
			{
				return _started[index];
			}
		}
	}

	private OnDemandStateMachineHost CreateHost()
	{
		var taskMonitor = new Mock<ITaskMonitor>();
		taskMonitor.Setup(static monitor => monitor.Forget(It.IsAny<Task>(), It.IsAny<string?>()))
				   .Callback((Task task, string? _) =>
							 {
								 lock (_started)
								 {
									 _started.Add(task);
								 }
							 });

		return new OnDemandStateMachineHost
			   {
				   LoggerBase = Mock.Of<ILogger<Xtate.StateMachineHost.Services.StateMachineHost>>(),
				   IoProcessorHosts = IoProcessorHosts(),
				   StateMachineScopeManager = _scopeManager.Object,
				   ScopeManager = _scopeManager.Object,
				   OnDemandScopeManager = _scopeManager.Object,
				   SuspendedEventScheduler = _scheduler.Object,
				   HostSuspendSignal = _suspendSignal,
				   TimeProvider = _clock,
				   TaskMonitor = taskMonitor.Object,
				   Logger = _recorder
			   };
	}

	private async IAsyncEnumerable<IIoProcessorHost> IoProcessorHosts()
	{
		await Task.CompletedTask;

		yield return _ioProcessorHost.Object;
	}

	private void VerifyReturned(Times times) =>
		_scopeManager.Verify(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()), times);

	private void AssertOneRecord(Level level, int eventId)
	{
		var record = _recorder.Records.Single();

		Assert.AreEqual(level, record.Level);
		Assert.AreEqual(eventId, record.EventId);
		Assert.Contains(substring: "kept-machine", record.Message!);
		Assert.Contains(substring: "kept-send", record.Message!);
	}

	private DueEvent CreateDueEvent(CancellationToken token)
	{
		var routerEvent = new Mock<IRouterEvent>();
		routerEvent.SetupGet(static e => e.DelayMs).Returns(60_000);
		routerEvent.SetupGet(static e => e.OriginType).Returns(new FullUri("urn:local-scheduler"));
		routerEvent.SetupGet(static e => e.SendId).Returns(Send);
		routerEvent.SetupGet(static e => e.SenderServiceId).Returns(Session);
		routerEvent.SetupGet(static e => e.Target).Returns(new FullUri("urn:target"));

		return new DueEvent(Session, new PersistedScheduledEvent(routerEvent.Object, _clock.GetUtcNow()), token);
	}
}
