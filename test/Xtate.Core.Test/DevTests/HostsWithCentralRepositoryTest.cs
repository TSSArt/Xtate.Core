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

using System.IO;
using System.Threading;
using Xtate.Class;
using Xtate.Core.Test.UnitTests;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options.DependencyInjection;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.DependencyInjection;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.DependencyInjection;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     Two hosts with one storage and one central repository (<see cref="InMemoryMachineRepository" />): a state machine
///     is in the memory of one of them at a time, whichever, and its events find it.
/// </summary>
[TestClass]
public class HostsWithCentralRepositoryTest
{
	private const int ReadTreesFailedEventId = 15612;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="entered" /></onentry>
								       <transition event="ping"><log label="ping" /></transition>
								       <transition event="busy"><log label="busy" /></transition>
								       <transition event="finish" target="fin" />
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	private const string WithEventLater = """
										  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										    <state id="s">
										      <onentry><send event="late" delay="3600s" /><log label="entered" /></onentry>
										      <transition event="late"><log label="late" /></transition>
										      <transition event="ping"><log label="ping" /></transition>
										      <transition event="error" target="failed" />
										    </state>
										    <final id="failed"><onentry><log label="failed" /></onentry></final>
										  </scxml>
										  """;

	private const string WithWork = """
									<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
									  <state id="s">
									    <onentry><log label="entered" /></onentry>
									    <transition event="later" target="t"><log label="work" /><send event="late" delay="3600s" /></transition>
									    <transition event="invoke" target="i"><log label="work" /></transition>
									  </state>
									  <state id="t">
									    <transition event="ping"><log label="ping" /></transition>
									    <transition event="error"><log label="error" /></transition>
									  </state>
									  <state id="i">
									    <invoke type="scxml">
									      <content>
									        <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null"><state id="w" /></scxml>
									      </content>
									    </invoke>
									    <transition event="ping"><log label="ping" /></transition>
									    <transition event="error"><log label="error" /></transition>
									  </state>
									</scxml>
									""";

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	private readonly SchedulerClock _clock = new();

	private readonly InMemoryMachineRepository _repository;

	private readonly StateMachinePersistenceTest.TestStorage _storage = new();

	public HostsWithCentralRepositoryTest() => _repository = new InMemoryMachineRepository(_clock);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventInOneHost_ResumesTheMachineThatFellAsleepInTheOther()
	{
		var sessionId = SessionId.FromString(@"central-asleep");

		await using var first = await StartHost();
		await using var second = await StartHost();

		await FallAsleep(first, sessionId, Machine);
		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);

		await _repository.WaitForOwner(sessionId, second.Connection);
		Assert.AreEqual(expected: 0, first.Labels.Count(@"ping"));
		Assert.AreEqual(expected: 0, second.Labels.Count(@"entered"));

		// The first host knows that the machine is not there any more, and where it is.
		var elsewhere = await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => first.Send(sessionId, name: @"ping").AsTask());

		Assert.AreEqual(expected: "net.pipe", elsewhere.GetHostUri("net.pipe")?.Scheme);
		Assert.IsNull(elsewhere.GetHostUri("https"));
	}

	/// <summary>The first host has the files of the machine open and it is in no tree yet: it has the machine already.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task EventsInBothHostsAtOnce_ResumeTheMachineInTheOneThatClaimedIt()
	{
		var sessionId = SessionId.FromString(@"central-both-at-once");
		var directory = Path.Combine(Path.GetTempPath(), "xtate-" + Guid.NewGuid().ToString("N"));
		var hold = new StorageHold();

		try
		{
			await using var first = await StartHost(directory, hold);
			await using var second = await StartHost(directory);

			await FallAsleep(first, sessionId, Machine);

			var opened = hold.HoldNext();
			var ping = first.Send(sessionId, name: @"ping").AsTask();

			try
			{
				await opened;

				var elsewhere = await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => second.Send(sessionId, name: @"ping").AsTask());

				Assert.IsNotNull(elsewhere.GetHostUri("net.pipe"));

				// Another start in the same host is refused, and does not give the claim of the first one back.
				await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => first.Resume(sessionId));
			}
			finally
			{
				hold.Release();
			}

			await ping;
			await first.Labels.WaitFor(label: @"ping", count: 1);
			await _repository.WaitForOwner(sessionId, first.Connection);

			Assert.AreEqual(expected: 0, second.Labels.Count(@"ping"));
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostThatCannotReadTheMachine_LeavesItToTheOther()
	{
		var sessionId = SessionId.FromString(@"central-not-read");
		var hold = new StorageHold();

		await using var first = await StartHost(hold: hold);
		await using var second = await StartHost();

		await FallAsleep(first, sessionId, Machine);

		var opened = hold.HoldNext();
		var ping = first.Send(sessionId, name: @"ping").AsTask();

		await opened;
		hold.Fail(new IOException("The storage cannot be read."));

		await Assert.ThrowsExactlyAsync<IOException>(() => ping);
		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspendedWhileItReadsTheMachine_GivesItBackBeforeItIsSuspended()
	{
		var sessionId = SessionId.FromString(@"central-suspend-at-read");
		var hold = new StorageHold();

		await using var first = await StartHost(hold: hold);
		await using var second = await StartHost();

		await FallAsleep(first, sessionId, Machine);

		var opened = hold.HoldNext();
		var ping = first.Send(sessionId, name: @"ping").AsTask();

		await opened;

		var suspend = first.Suspend();

		Assert.IsFalse(suspend.IsCompleted);

		hold.Release();
		await suspend;

		await Assert.ThrowsExactlyAsync<EventRefusedException>(() => ping);
		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);

		Assert.AreEqual(expected: 0, first.Labels.Count(@"ping"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DelayedEventOfASleepingMachine_IsSentOnceInOneOfTheHosts()
	{
		var sessionId = SessionId.FromString(@"central-delayed");

		await using var first = await StartHost();
		await using var second = await StartHost();

		await FallAsleep(first, sessionId, WithEventLater);

		var late = Task.WhenAny(first.Labels.WaitFor(label: @"late", count: 1), second.Labels.WaitFor(label: @"late", count: 1));

		await PassAnHourUntil(late);
		await _repository.WaitForNoEvents();

		Assert.AreEqual(expected: 1, first.Labels.Count(@"late") + second.Labels.Count(@"late"));
		Assert.AreEqual(expected: 0, first.Labels.Count(@"failed") + second.Labels.Count(@"failed"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostThatIsSuspended_LeavesItsUnfinishedTreeToAHostThatRuns()
	{
		var sessionId = SessionId.FromString(@"central-host-suspended");

		await using var first = await StartHost();
		await using var second = await StartHost();

		await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);

		// The machine is in the middle of an event when the next one comes and the host is suspended.
		first.Labels.Hold(@"busy");
		await first.Send(sessionId, name: @"busy");
		await first.Labels.WaitFor(label: @"busy", count: 1);
		await first.Send(sessionId, name: @"ping");

		var suspend = first.Suspend();

		first.Labels.Release();
		await suspend;

		// Nobody sends anything to the second host: it takes the tree by itself.
		await _repository.WaitForOwner(sessionId, second.Connection);
		await second.Send(sessionId, name: @"finish");
		await second.Labels.WaitFor(label: @"fin", count: 1);

		Assert.AreEqual(expected: 1, first.Labels.Count(@"ping") + second.Labels.Count(@"ping"));
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task LostHost_LosesItsTreeAfterTheTimeoutAndIsNotHeardAnyMore()
	{
		var sessionId = SessionId.FromString(@"central-host-lost");

		await using var first = await StartHost();
		await using var second = await StartHost();

		await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);

		first.Connection.Lose();

		// It may be back within the time: until then the tree is its own.
		_clock.Advance(TimeSpan.FromSeconds(29));
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => second.Send(sessionId, name: @"ping").AsTask());

		_clock.Advance(TimeSpan.FromSeconds(1));
		await _repository.WaitForOwner(sessionId, second.Connection);
		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);

		// The lost host tells that its tree is suspended: that tree is in the second host now, and stays there.
		await first.Connection.TreeSuspended(sessionId, [sessionId], idle: true);
		await second.Send(sessionId, name: @"finish");
		await second.Labels.WaitFor(label: @"fin", count: 1);

		Assert.AreEqual(expected: 0, second.Labels.Count(@"entered"));
	}

	/// <summary>The host was silent for longer than it may be, and no other host took the machine: it is still its own.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostIsBackAndNobodyTookItsMachine_TheMachineGoesOn()
	{
		var sessionId = SessionId.FromString(@"central-back-in-time");

		await using var first = await StartHost();

		var stay = await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		first.Connection.Lose();
		_clock.Advance(TimeSpan.FromSeconds(40));
		first.Connection.Restore();

		// A host that comes now does not get it.
		await using var second = await StartHost();
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => second.Send(sessionId, name: @"ping").AsTask());

		await first.Send(sessionId, name: @"ping");
		await first.Send(sessionId, name: @"finish");
		await stay.GetResult();

		Assert.AreEqual(expected: "entered, ping, fin", first.Labels.ToString());
	}

	/// <summary>The machine only waits, so it writes nothing that could be refused: the host learns it from the repository.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostIsBackAndAnotherOneHasItsMachine_TheOldCopyIsStoppedAndTheOtherGoesOn()
	{
		var sessionId = SessionId.FromString(@"central-back-too-late");

		await using var first = await StartHost();
		await using var second = await StartHost();

		var stay = await first.Start(sessionId, WithEventLater);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		await LoseTo(second, first, sessionId);
		first.Connection.Restore();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => first.Send(sessionId, name: @"ping").AsTask());

		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);

		// Both copies had the delayed event: only the one that is left sends it.
		await PassAnHourUntil(Task.WhenAny(first.Labels.WaitFor(label: @"late", count: 1), second.Labels.WaitFor(label: @"late", count: 1)));
		await _repository.WaitForNoEvents();

		Assert.AreEqual(expected: "entered", first.Labels.ToString());
		Assert.AreEqual(expected: "ping, late", second.Labels.ToString());

		// That the other host has the delayed event is no failure of this one.
		Assert.IsFalse(first.Log.Entries.Any(static entry => entry.Level == Level.Error));
	}

	/// <summary>
	///     An invoked machine of the old copy writes first. Its parent must not take the refusal for an error of the
	///     machine.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task WriteOfTheOldCopyIsRefused_ItsWholeTreeIsStoppedAndTheOtherGoesOn()
	{
		var sessionId = SessionId.FromString(@"central-write-refused");

		await using var first = await StartHost();
		await using var second = await StartHost();

		var stay = await first.Start(sessionId, ContextCheckPointFailureDefectTest.ParentWithChild);
		await first.States.WaitForWaiting(2);

		first.Labels.Hold(@"child-first");
		await first.Send(sessionId, name: @"go");
		await first.Labels.WaitFor(label: @"child-first", count: 1);
		await first.States.WaitForWaiting(1);

		await LoseTo(second, first, sessionId);
		await second.Labels.WaitFor(label: @"child-first", count: 1);

		first.Connection.TellsOfLostTrees = false;
		first.Connection.Restore();

		// An event for the parent, which only waits, is not taken, and the sender learns where the machine is.
		var elsewhere = await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => first.Send(sessionId, name: @"touch").AsTask());
		Assert.IsNotNull(elsewhere.GetHostUri("net.pipe"));
		Assert.IsNotNull(elsewhere.GetHostUri("http"));

		first.Labels.Release();

		// The parent is suspended, or its own last write was refused.
		var ended = await Assert.ThrowsAsync<Exception>(() => stay.GetResult().AsTask());
		Assert.IsTrue(ended is StateMachineSuspendedException or CheckPointFailedException, ended.ToString());

		await second.Send(sessionId, name: @"go");
		await second.Labels.WaitForAny(@"child-second", @"error");

		Assert.AreEqual(expected: "child-first", first.Labels.ToString());
		Assert.AreEqual(expected: "child-first, child-second", second.Labels.ToString());
	}

	/// <summary>The old copy comes to its end: what the machine keeps belongs to the other host, and stays.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task OldCopyEnds_NothingOfTheMachineIsRemoved()
	{
		var sessionId = SessionId.FromString(@"central-old-copy-ends");

		await using var first = await StartHost();
		await using var second = await StartHost();

		var stay = await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		first.Labels.Hold(@"fin");
		second.Labels.Hold(@"fin");
		await first.Send(sessionId, name: @"finish");
		await first.Labels.WaitFor(label: @"fin", count: 1);

		await LoseTo(second, first, sessionId);
		await second.Labels.WaitFor(label: @"fin", count: 1);

		first.Connection.TellsOfLostTrees = false;
		first.Connection.Restore();
		first.Labels.Release();

		// Its end is not the end of the machine.
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => stay.GetResult().AsTask());

		Assert.IsTrue(_storage.ContainsPartition("sm-" + sessionId));
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => first.Send(sessionId, name: @"ping").AsTask());

		second.Labels.Release();
		await _storage.WaitForRemoval("sm-" + sessionId);
	}

	/// <summary>
	///     The delayed event and the invoke are not started. That is no error of the machine, which would go another way
	///     by it.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow("later")]
	[DataRow("invoke")]
	public async Task OldCopyStartsADelayedEventOrAnInvoke_TheMachineGetsNoError(string eventName)
	{
		var sessionId = SessionId.FromString(@"central-old-copy-starts-" + eventName);

		await using var first = await StartHost();
		await using var second = await StartHost();

		var stay = await first.Start(sessionId, WithWork);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		first.Labels.Hold(@"work");
		await first.Send(sessionId, eventName);
		await first.Labels.WaitFor(label: @"work", count: 1);

		await LoseTo(second, first, sessionId);
		await second.Labels.WaitFor(label: @"work", count: 1);

		first.Connection.TellsOfLostTrees = false;
		first.Connection.Restore();
		first.Labels.Release();
		await Assert.ThrowsAsync<Exception>(() => stay.GetResult().AsTask());

		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);

		Assert.AreEqual(expected: "entered, work", first.Labels.ToString());
		Assert.AreEqual(expected: "work, ping", second.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task OldCopyIsDestroyed_TheCallerLearnsThatTheMachineIsInTheOtherHost()
	{
		var sessionId = SessionId.FromString(@"central-old-copy-destroyed");

		await using var first = await StartHost();
		await using var second = await StartHost();

		await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		await LoseTo(second, first, sessionId);
		first.Connection.TellsOfLostTrees = false;
		first.Connection.Restore();

		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => first.Destroy(sessionId).AsTask());

		await second.Send(sessionId, name: @"ping");
		await second.Labels.WaitFor(label: @"ping", count: 1);
	}

	/// <summary>
	///     The other host left the tree before the first one was back: nobody has it, and the first one still has its old
	///     copy.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task OtherHostLeftTheTreeUnfinished_TheFirstHostResumesItAfterItsOldCopyIsGone()
	{
		var sessionId = SessionId.FromString(@"central-back-to-the-first");

		await using var first = await StartHost();

		var stay = await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);
		await first.Send(sessionId, name: @"ping");
		await first.Labels.WaitFor(label: @"ping", count: 1);
		await first.States.WaitForWaiting(1);

		await using (var second = await StartHost())
		{
			await LoseTo(second, first, sessionId);
			await second.Send(sessionId, name: @"ping");
			await second.Labels.WaitFor(label: @"ping", count: 1);
			await second.Suspend();
		}

		first.Connection.Restore();
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());

		await _repository.WaitForOwner(sessionId, first.Connection);
		await first.Send(sessionId, name: @"finish");
		await _storage.WaitForRemoval("sm-" + sessionId);
	}

	/// <summary>An invoked machine is not lost by a short outage either: its tree is resumed as a whole.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task InvokedMachineWritesWhileTheRepositoryIsNotReached_ItGoesOnAfterTheResume()
	{
		var sessionId = SessionId.FromString(@"central-invoked-without-connection");

		await using var first = await StartHost();

		var stay = await first.Start(sessionId, ContextCheckPointFailureDefectTest.ParentWithChild);
		await first.States.WaitForWaiting(2);

		first.Labels.Hold(@"child-first");
		await first.Send(sessionId, name: @"go");
		await first.Labels.WaitFor(label: @"child-first", count: 1);
		await first.States.WaitForWaiting(1);

		first.Connection.Lose();
		first.Labels.Release();
		await Assert.ThrowsAsync<Exception>(() => stay.GetResult().AsTask());

		first.Connection.Restore();
		await first.Labels.WaitFor(label: @"child-first", count: 2);
		await first.Send(sessionId, name: @"go");
		await first.Labels.WaitForAny(@"child-second", @"error");

		Assert.AreEqual(expected: "child-first, child-first, child-second", first.Labels.ToString());
	}

	/// <summary>The other host looks in a wrong folder. The machine of the first one is untouched, and still its own.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task OtherHostCannotResumeTheTreeOfALostHost_ItGoesOnWhenItsHostIsBack()
	{
		var sessionId = SessionId.FromString(@"central-failed-elsewhere");

		await using var first = await StartHost();

		await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		await using var second = await StartHost(directory: @"wrong");

		first.Connection.Lose();
		_clock.Advance(InMemoryMachineRepository.HostTimeout);
		await _repository.WaitForFailure(sessionId, second.Connection);
		await _repository.WaitForOwner(sessionId, first.Connection);

		first.Connection.Restore();
		await first.Send(sessionId, name: @"ping");
		await first.Labels.WaitFor(label: @"ping", count: 1);

		Assert.AreEqual(expected: "entered, ping", first.Labels.ToString());
	}

	/// <summary>
	///     The machine could not be kept while the repository was not reached: it left the memory, and is still
	///     registered here.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task MachineWritesWhileTheRepositoryIsNotReached_TheSameHostResumesItWhenItIsBack()
	{
		var sessionId = SessionId.FromString(@"central-write-without-connection");

		await using var first = await StartHost();
		await using var second = await StartHost();

		var stay = await first.Start(sessionId, Machine);
		await first.Labels.WaitFor(label: @"entered", count: 1);
		await first.States.WaitForWaiting(1);

		first.Labels.Hold(@"busy");
		await first.Send(sessionId, name: @"busy");
		await first.Labels.WaitFor(label: @"busy", count: 1);

		first.Connection.Lose();
		first.Labels.Release();
		await Assert.ThrowsExactlyAsync<CheckPointFailedException>(() => stay.GetResult().AsTask());

		first.Connection.Restore();
		await first.Labels.WaitFor(label: @"busy", count: 2);

		Assert.AreEqual(expected: "entered, busy, busy", first.Labels.ToString());
		Assert.AreEqual(expected: "", second.Labels.ToString());
	}

	/// <summary>
	///     No time passes: the host that starts asks for the machines at its address, and does not wait until the old one
	///     is lost.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostStartedAgainAtItsAddress_ResumesItsMachinesAtOnce()
	{
		var sessionId = SessionId.FromString(@"central-started-again");

		await using var crashed = await StartHost();
		await using var second = await StartHost();

		await crashed.Start(sessionId, Machine);
		await crashed.Labels.WaitFor(label: @"entered", count: 1);
		await crashed.States.WaitForWaiting(1);
		crashed.Connection.Lose();

		await using var startedAgain = await StartHost(inPlaceOf: crashed);

		await _repository.WaitForClaim(sessionId, startedAgain.Connection);
		await startedAgain.Send(sessionId, name: @"ping");
		await startedAgain.Labels.WaitFor(label: @"ping", count: 1);

		// It is heard again: the time of the old one does not run any more.
		_clock.Advance(TimeSpan.FromSeconds(30));
		await Assert.ThrowsExactlyAsync<StateMachineInAnotherHostException>(() => second.Send(sessionId, name: @"ping").AsTask());

		Assert.AreEqual(expected: "ping", startedAgain.Labels.ToString());
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostThatDoesNotReachTheRepository_StartsNoMachine()
	{
		await using var host = await StartHost();

		host.Connection.Lose();

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.Start(SessionId.FromString(@"central-not-reached"), Machine));
		Assert.AreEqual(expected: 0, host.Labels.Count(@"entered"));
	}

	/// <summary>The folder of a host is set wrong: it finds no files of the machines of the others.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostThatLooksInTheWrongFolder_DoesNotTakeTheMachineFromTheOthers()
	{
		var sessionId = SessionId.FromString(@"central-wrong-folder");
		var directory = Path.Combine(Path.GetTempPath(), "xtate-" + Guid.NewGuid().ToString("N"));

		try
		{
			await using var first = await StartHost();
			await using var wrong = await StartHost(directory);

			await FallAsleep(first, sessionId, Machine);
			await Assert.ThrowsExactlyAsync<PersistenceException>(() => wrong.Send(sessionId, name: @"ping").AsTask());

			await first.Send(sessionId, name: @"ping");
			await first.Labels.WaitFor(label: @"ping", count: 1);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task DueEventAHostCannotGiveToItsMachine_GoesToAnotherHost()
	{
		var sessionId = SessionId.FromString(@"central-due-in-wrong-folder");
		var directory = Path.Combine(Path.GetTempPath(), "xtate-" + Guid.NewGuid().ToString("N"));

		try
		{
			await using (var first = await StartHost())
			{
				await FallAsleep(first, sessionId, WithEventLater);
			}

			await using var wrong = await StartHost(directory);

			_clock.Advance(TimeSpan.FromHours(1));
			await _repository.WaitForFailure(sessionId, wrong.Connection);

			// No time passes: the event does not wait for the host that failed.
			await using var second = await StartHost();
			await second.Labels.WaitFor(label: @"late", count: 1);
			await _repository.WaitForNoEvents();

			Assert.AreEqual(expected: 0, wrong.Labels.Count(@"late"));
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>The hosts are processes that share nothing but a folder and the repository.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostsThatShareAFolder_PassAMachineToEachOther()
	{
		var sessionId = SessionId.FromString(@"central-folder");
		var directory = Path.Combine(Path.GetTempPath(), "xtate-" + Guid.NewGuid().ToString("N"));

		try
		{
			await using var first = await StartHost(directory);
			await using var second = await StartHost(directory);

			await FallAsleep(first, sessionId, WithEventLater);
			await second.Send(sessionId, name: @"ping");
			await second.Labels.WaitFor(label: @"ping", count: 1);

			// The machine is in the second host now: it leaves it to the first one, which gives it the event that is due.
			await second.Suspend();
			await _repository.WaitForOwner(sessionId, first.Connection);

			var late = first.Labels.WaitFor(label: @"late", count: 1);

			await PassAnHourUntil(late);

			Assert.AreEqual(expected: 0, second.Labels.Count(@"late"));
			Assert.AreEqual(expected: 0, first.Labels.Count(@"failed") + second.Labels.Count(@"failed"));
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task UnfinishedTreesThatCannotBeRead_AreAnErrorAndAreReadAgain()
	{
		var log = new RecordingLog();
		var written = new TaskCompletionSource<RecordingLog.Entry>(TaskCreationOptions.RunContinuationsAsynchronously);
		var directory = new Mock<IStateMachineDirectory>();
		directory.Setup(static value => value.ReadLostTrees()).Returns(AsyncSequence.Of<SessionId>());

		var readAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		directory.SetupSequence(static value => value.ReadUnfinishedTrees()).Throws(new IOException("The repository fails.")).Returns(ReadUntilStopped(readAgain, stopped));
		log.OnWrite = entry =>
					  {
						  if (entry.EventId == ReadTreesFailedEventId)
						  {
							  written.TrySetResult(entry);
						  }

						  return default;
					  };

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(_storage);
																												 services.AddConstant(directory.Object);
																												 services.AddConstant<ILogProvider>(log);
																												 services.AddConstant<TimeProvider>(_clock);
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		Assert.AreEqual(Level.Error, (await written.Task).Level);
		Assert.IsFalse(readAgain.Task.IsCompleted);

		await _clock.AdvanceUntil(readAgain.Task, TimeSpan.FromSeconds(1));
		await readAgain.Task;

		await host.Suspend();
		await stopped.Task;
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostDisposedWithoutAStop_TakesNoUnfinishedTreeAnyMore()
	{
		var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var directory = new Mock<IStateMachineDirectory>();
		directory.Setup(static value => value.ReadLostTrees()).Returns(AsyncSequence.Of<SessionId>());

		directory.Setup(static value => value.ReadUnfinishedTrees()).Returns(ReadUntilStopped(reading, stopped));

		await using (var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											  {
																												  services.AddConstant<IStorageProvider>(_storage);
																												  services.AddConstant(directory.Object);
																											  }))
		{
			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Start();
			await reading.Task;
		}

		await stopped.Task;
	}

	/// <summary>The suspend came while the host was starting: a tree given to it now would wait for a host that takes none.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task HostSuspendedBeforeItResumesTheUnfinishedTrees_AsksForNone()
	{
		var directory = new Mock<IStateMachineDirectory>();
		directory.Setup(static value => value.ReadLostTrees()).Returns(AsyncSequence.Of<SessionId>());

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(_storage);
																												 services.AddConstant(directory.Object);
																											 });

		var scopeManager = await container.GetRequiredService<IPersistedStateMachineScopeManager>();

		await scopeManager.SuspendAll();
		await scopeManager.ResumeAll();

		directory.Verify(static value => value.ReadUnfinishedTrees(), Times.Never);
	}

	/// <summary>A directory with no unfinished tree that would name one later.</summary>
	private static async IAsyncEnumerable<SessionId> ReadUntilStopped(TaskCompletionSource reading, TaskCompletionSource stopped, [EnumeratorCancellation] CancellationToken token = default)
	{
		reading.TrySetResult();

		try
		{
			await Task.Delay(Timeout.InfiniteTimeSpan, token);
		}
		finally
		{
			stopped.TrySetResult();
		}

		yield break;
	}

	/// <summary>A machine in the first host sends to the address of the first host. The target is in the second one.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow("net.pipe")]
	[DataRow("http")]
	public async Task EventForAnAddressOfThisHost_GoesToTheHostThatHasTheMachine(string type)
	{
		var sessionId = SessionId.FromString(@"central-forwarded-" + type.Replace(oldValue: ".", newValue: "-"));

		await using var first = await StartHost();
		await using var second = await StartHost();

		await second.Start(sessionId, Machine);
		await second.Labels.WaitFor(label: @"entered", count: 1);

		await first.Start(SessionId.New(), Sender(type, first.AddressOf(type, sessionId)));
		await second.Labels.WaitFor(label: @"ping", count: 1);

		Assert.AreEqual(expected: 0, first.Labels.Count(@"failed"));
	}

	/// <summary>A machine in a third host sends to the address of the first host, which tells it where the target is.</summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow("net.pipe")]
	[DataRow("http")]
	public async Task EventThatComesToTheWrongHost_IsRedirectedToTheHostThatHasTheMachine(string type)
	{
		var sessionId = SessionId.FromString(@"central-redirected-" + type.Replace(oldValue: ".", newValue: "-"));

		await using var first = await StartHost();
		await using var second = await StartHost();
		await using var third = await StartHost();

		await second.Start(sessionId, Machine);
		await second.Labels.WaitFor(label: @"entered", count: 1);

		await third.Start(SessionId.New(), Sender(type, first.AddressOf(type, sessionId)));
		await second.Labels.WaitFor(label: @"ping", count: 1);

		Assert.AreEqual(expected: 0, third.Labels.Count(@"failed"));
	}

	private static string Sender(string type, string target) =>
		$"""
		 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
		   <state id="s">
		     <onentry><send event="ping" type="{type}" target="{target}" /></onentry>
		     <transition event="error" target="failed" />
		   </state>
		   <final id="failed"><onentry><log label="failed" /></onentry></final>
		 </scxml>
		 """;

	/// <summary>The first host runs on without the repository, and the second one gets its machine.</summary>
	private async Task LoseTo(Host second, Host first, SessionId sessionId)
	{
		first.Connection.Lose();
		_clock.Advance(InMemoryMachineRepository.HostTimeout);

		await _repository.WaitForOwner(sessionId, second.Connection);
	}

	private async Task FallAsleep(Host host, SessionId sessionId, string machine)
	{
		var stay = await host.Start(sessionId, machine);
		var result = stay.GetResult().AsTask();

		await host.Labels.WaitFor(label: @"entered", count: 1);
		await _clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);
		await _repository.WaitForOwner(sessionId, connection: null);
	}

	/// <summary>
	///     The event is due after the hour. After it the time passes in steps shorter than the idle time: a tree that takes
	///     the event back must not count as idle while it writes the event to its storage.
	/// </summary>
	private async Task PassAnHourUntil(Task task)
	{
		_clock.Advance(TimeSpan.FromHours(1));

		await _clock.AdvanceUntil(task, TimeSpan.FromSeconds(1));
		await task;
	}

	/// <param name="directory">The folder the hosts share; without it they share the memory of the test.</param>
	/// <param name="hold">Lets the test stop the host between the opening of a storage and its use.</param>
	/// <param name="inPlaceOf">The host whose address the new one has for the repository.</param>
	private async Task<Host> StartHost(string? directory = null, StorageHold? hold = null, Host? inPlaceOf = null)
	{
		var pipe = Guid.NewGuid().ToString("N");
		var url = $"http://localhost:{TestPort.Next()}/";
		var connection = _repository.Connect(inPlaceOf?.Connection.Address ?? new Uri($"net.pipe://localhost/{pipe}/"), new Uri(url));
		var labels = new Labels();
		var log = new RecordingLog();
		var states = new PersistedTestHost.InterpreterStates();

		var container = Container.Create<HttpIoProcessorModule, NamedPipeIoProcessorModule, OnDemandPersistenceModule>(
			services =>
			{
				if (directory is null)
				{
					services.AddConstant<IStorageProvider>(_storage);
				}
				else
				{
					services.AddConstant(Mock.Of<IFileStorageOptions>(options => options.Directory == directory));
					services.AddImplementation<FileStorageProvider>().For<IStorageProvider>();
				}

				if (hold is not null)
				{
					services.AddConstant(hold);
					services.AddDecorator<HeldStorageProvider>().For<IStorageProvider>();
				}

				services.AddConstant(connection);
				services.AddDecorator<OwnedStorageProvider>().For<IStorageProvider>();
				services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
				services.AddConstant(Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
				services.AddConstant<IStateMachineDirectory>(connection);
				services.AddConstant<ISuspendedEventScheduler>(connection);
				services.AddConstant<ILogController>(labels);
				services.AddConstant<ILogProvider>(log);
				services.AddConstant(states);
				services.AddImplementation<PersistedTestHost.StateWitness>().For<INotifyStateChanged>();
				services.AddConstant<TimeProvider>(_clock);
				services.Configure<NamedPipeIoProcessorOptions>(options => options.Name = pipe);
				services.Configure<HttpIoProcessorOptions>(options => options.Binding = url);
				services.Configure<HttpIoProcessorOptions>(options => options.PublicBaseUrl = url);
			});

		await (await container.GetRequiredService<IPersistedStateMachineHost>()).Start();

		return new Host(container, connection, labels, log, states, pipe, url);
	}

	/// <summary>Holds one storage that was opened back until the test releases it.</summary>
	private sealed class StorageHold
	{
		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private TaskCompletionSource? _opened;

		/// <summary>The storage that is opened next is held back.</summary>
		/// <returns>Completes when it is open.</returns>
		public Task HoldNext()
		{
			var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			Volatile.Write(ref _opened, opened);

			return opened.Task;
		}

		public void Release() => _released.TrySetResult();

		/// <summary>The storage that is held back is not given out.</summary>
		public void Fail(Exception exception) => _released.TrySetException(exception);

		public Task Opened()
		{
			if (Interlocked.Exchange(ref _opened, value: null) is not { } opened)
			{
				return Task.CompletedTask;
			}

			opened.SetResult();

			return _released.Task;
		}
	}

	[InstantiatedByIoC]
	private sealed class HeldStorageProvider(IStorageProvider storageProvider) : IStorageProvider
	{
		public required StorageHold Hold { private get; [SetByIoC] init; }

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			var storage = await storageProvider.GetTransactionalStorage(partition, section, key);

			try
			{
				await Hold.Opened();
			}
			catch
			{
				await storage.DisposeAsync();

				throw;
			}

			return storage;
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => storageProvider.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => storageProvider.RemoveAllTransactionalStorage(partition, section);

	#endregion
	}

	/// <summary>The storage of the state machines asks the repository who writes.</summary>
	[InstantiatedByIoC]
	private sealed class OwnedStorageProvider(IStorageProvider storageProvider) : IStorageProvider
	{
		public required InMemoryMachineRepository.Connection Connection { private get; [SetByIoC] init; }

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			Connection.ThrowIfLocked(partition);

			return new OwnedStorage(await storageProvider.GetTransactionalStorage(partition, section, key), () => Connection.ThrowIfLocked(partition));
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key)
		{
			Connection.ThrowIfLocked(partition);

			return storageProvider.RemoveTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section)
		{
			Connection.ThrowIfLocked(partition);

			return storageProvider.RemoveAllTransactionalStorage(partition, section);
		}

	#endregion
	}

	private sealed class OwnedStorage(ITransactionalStorage storage, Action throwIfLocked) : ITransactionalStorage
	{
	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => storage.DisposeAsync();

	#endregion

	#region Interface IDisposable

		public void Dispose() => storage.Dispose();

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => storage.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => storage.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => storage.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => storage.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public ValueTask CheckPoint(int level)
		{
			throwIfLocked();

			return storage.CheckPoint(level);
		}

		public ValueTask Shrink()
		{
			throwIfLocked();

			return storage.Shrink();
		}

	#endregion
	}

	private sealed class Host(
		Container container,
		InMemoryMachineRepository.Connection connection,
		Labels labels,
		RecordingLog log,
		PersistedTestHost.InterpreterStates states,
		string pipe,
		string url) : IAsyncDisposable
	{
		public InMemoryMachineRepository.Connection Connection => connection;

		public Labels Labels => labels;

		public RecordingLog Log => log;

		/// <summary>A machine that waits has written everything before: a resume repeats none of it.</summary>
		public PersistedTestHost.InterpreterStates States => states;

	#region Interface IAsyncDisposable

		public async ValueTask DisposeAsync()
		{
			await Suspend();
			await container.DisposeAsync();
		}

	#endregion

		public string AddressOf(string type, SessionId sessionId) => type == "http" ? $"{url}session/{sessionId.Value}" : $"net.pipe://localhost/{pipe}/#_session_{sessionId.Value}";

		public async Task<StateMachineResult> Start(SessionId sessionId, string machine)
		{
			var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

			return await scopeManager.Start(new ScxmlStringStateMachine(machine) { SessionId = sessionId }, SecurityContext.FullAccess);
		}

		public async Task<StateMachineResult> Resume(SessionId sessionId)
		{
			var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

			return await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.FullAccess);
		}

		public async ValueTask Send(SessionId sessionId, string name)
		{
			var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
		}

		public async ValueTask Destroy(SessionId sessionId) => await (await container.GetRequiredService<IStateMachineScopeManager>()).Destroy(sessionId);

		public async Task Suspend() => await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
	}
}
