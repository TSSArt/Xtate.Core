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

	private static readonly SessionId Root = SessionId.FromString("kept-root");

	private static readonly SessionId OtherRoot = SessionId.FromString("other-root");

	private static readonly SessionId Session = SessionId.FromString("kept-machine");

	private static readonly SendId Send = SendId.FromString("kept-send");

	private readonly SchedulerClock _clock = new();

	private readonly Mock<IStateMachineDirectory> _directory = new();

	private readonly Channel<DueEvent> _dueEvents = Channel.CreateUnbounded<DueEvent>();

	private readonly Mock<IIoProcessorHost> _ioProcessorHost = new();

	private readonly LogRecorder<OnDemandStateMachineHost> _recorder = new();

	private readonly Mock<ISuspendedEventScheduler> _scheduler = new();

	private readonly Mock<IOnDemandStateMachineScopeManager> _scopeManager = new();

	private readonly List<Task> _started = [];

	public OnDemandStateMachineHostTest()
	{
		_directory.Setup(static directory => directory.GetUnfinishedTrees()).Returns(new ValueTask<IReadOnlyList<SessionId>>([]));
		_directory.Setup(static directory => directory.FindRoot(Session)).Returns(new ValueTask<SessionId?>(Root));
		_scheduler.Setup(static scheduler => scheduler.ReadDueEvents()).Returns(() => _dueEvents.Reader.ReadAllAsync());
	}

	[TestMethod]
	public async Task DueEvent_IsReturnedToItsStateMachineAndThenCompleted()
	{
		var dueEvent = CreateDueEvent(CancellationToken.None);
		var steps = new List<string>();

		_scopeManager.Setup(manager => manager.ReturnDueEvent(Root, Session, dueEvent.Event, It.IsAny<CancellationToken>())).Callback(() => steps.Add("returned"));
		_scheduler.Setup(scheduler => scheduler.CompleteEvent(dueEvent)).Callback(() => steps.Add("completed"));

		await Run(dueEvent);

		Assert.AreSequenceEqual(["returned", "completed"], steps);
	}

	[TestMethod]
	public async Task DueEventRefusedByItsStateMachine_IsReturnedAgainAfterASecond()
	{
		var dueEvent = CreateDueEvent(CancellationToken.None);
		var refused = false;

		_scopeManager.Setup(manager => manager.ReturnDueEvent(Root, Session, dueEvent.Event, It.IsAny<CancellationToken>()))
					 .Callback(() =>
							   {
								   if (!refused)
								   {
									   refused = true;

									   throw new EventRefusedException("Not in memory.");
								   }
							   });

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

		_directory.Setup(static directory => directory.FindRoot(Session)).Returns(new ValueTask<SessionId?>((SessionId?)null));

		await Run(dueEvent);

		VerifyReturned(Times.Never());
		_scheduler.Verify(scheduler => scheduler.CompleteEvent(dueEvent), Times.Once);
		AssertOneProblem(Level.Warning, MachineUnknownEventId);
	}

	[TestMethod]
	public async Task DueEventThatCannotBeSent_StaysKeptAndIsLoggedAsAnErrorWithItsSessionAndSendId()
	{
		_scopeManager.Setup(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()))
					 .Throws(new InvalidOperationException("The machine cannot take the event."));

		await Run(CreateDueEvent(CancellationToken.None));

		_scheduler.Verify(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>()), Times.Never);
		AssertOneProblem(Level.Error, SendFailedEventId);
		Assert.IsInstanceOfType<InvalidOperationException>(_recorder.Records.Single().Entity);
	}

	[TestMethod]
	public async Task SentEventWhoseRemovalIsNotWritten_IsLoggedAsAWarningWithItsSessionAndSendId()
	{
		_scheduler.Setup(static scheduler => scheduler.CompleteEvent(It.IsAny<DueEvent>())).Throws(new InvalidOperationException("The storage fails."));

		await Run(CreateDueEvent(CancellationToken.None));

		VerifyReturned(Times.Once());
		AssertOneProblem(Level.Warning, SentNotRemovedEventId);
	}

	[TestMethod]
	public async Task UnfinishedTreeThatCannotBeResumed_DoesNotHoldUpTheNextOne()
	{
		_directory.Setup(static directory => directory.GetUnfinishedTrees()).Returns(new ValueTask<IReadOnlyList<SessionId>>([OtherRoot, Root]));
		_scopeManager.Setup(static manager => manager.ResumeTree(OtherRoot)).Throws(new InvalidOperationException("The tree cannot be resumed."));

		await Run();

		_scopeManager.Verify(static manager => manager.ResumeTree(Root), Times.Once);
	}

	/// <summary>A host that did not start may be started again, as when the port of its I/O processor was busy.</summary>
	[TestMethod]
	public async Task HostThatStartsAtTheSecondTry_ResumesAndSendsOnce()
	{
		_directory.Setup(static directory => directory.GetUnfinishedTrees()).Returns(new ValueTask<IReadOnlyList<SessionId>>([Root]));
		_ioProcessorHost.SetupSequence(static ioProcessorHost => ioProcessorHost.Start()).Throws(new InvalidOperationException("The port is busy.")).Returns(default(ValueTask));
		_dueEvents.Writer.TryWrite(CreateDueEvent(CancellationToken.None));
		_dueEvents.Writer.Complete();

		IStateMachineHost host = CreateHost();

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.Start().AsTask());

		Assert.IsEmpty(_started);

		await host.Start();
		await WhenAllEnded();

		_scopeManager.Verify(static manager => manager.ResumeTree(Root), Times.Once);
		VerifyReturned(Times.Once());
	}

	[TestMethod]
	[Ignore("OnDemandStateMachineHost goes on after Stop: an event that becomes due then, and an unfinished tree that is not resumed yet, bring a state machine to memory in a stopped host")]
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
				   ScopeManager = () => new ValueTask<IPersistedStateMachineScopeManager>(_scopeManager.Object),
				   OnDemandScopeManager = _scopeManager.Object,
				   StateMachineDirectory = _directory.Object,
				   SuspendedEventScheduler = _scheduler.Object,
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
		_scopeManager.Verify(static manager => manager.ReturnDueEvent(It.IsAny<SessionId>(), It.IsAny<SessionId>(), It.IsAny<PersistedScheduledEvent>(), It.IsAny<CancellationToken>()), times);

	private void AssertOneProblem(Level level, int eventId)
	{
		var record = _recorder.Records.Single();

		Assert.AreEqual(level, record.Level);
		Assert.AreEqual(eventId, record.EventId);
		Assert.Contains(substring: "kept-machine", record.Message);
		Assert.Contains(substring: "kept-send", record.Message);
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
