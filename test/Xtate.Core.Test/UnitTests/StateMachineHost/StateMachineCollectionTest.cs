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
using Xtate.Interpreter;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class StateMachineCollectionTest
{
	private static readonly SessionId Session = SessionId.FromString("collection-session");

	private static readonly IncomingEvent Event = new() { Name = EventName.FromString("event") };

	[TestMethod]
	[DataRow(false, DisplayName = "Dispatch")]
	[DataRow(true, DisplayName = "Destroy")]
	public async Task SessionThatIsNotKnown_IsRefusedAtOnce(bool destroy)
	{
		var done = Call(new StateMachineCollection(), destroy);

		Assert.IsTrue(done.IsCompleted);
		Assert.IsFalse(await done);
	}

	[TestMethod]
	[DataRow(false, DisplayName = "Dispatch")]
	[DataRow(true, DisplayName = "Destroy")]
	public async Task StateMachineThatIsBeingStarted_IsWaitedFor(bool destroy)
	{
		var controller = new Mock<IStateMachineController>();
		var collection = new StateMachineCollection();
		collection.Register(Session);

		var done = Call(collection, destroy);
		Assert.IsFalse(done.IsCompleted);

		collection.SetController(Session, controller.Object);

		Assert.IsTrue(await done);
		controller.Verify(static c => c.Dispatch(Event, CancellationToken.None), destroy ? Times.Never : Times.Once);
		controller.Verify(static c => c.Destroy(null), destroy ? Times.Once : Times.Never);
	}

	[TestMethod]
	[DataRow(false, DisplayName = "Dispatch")]
	[DataRow(true, DisplayName = "Destroy")]
	public async Task StateMachineWhoseStartFails_IsRefused(bool destroy)
	{
		var collection = new StateMachineCollection();
		collection.Register(Session);

		var done = Call(collection, destroy);
		Assert.IsFalse(done.IsCompleted);

		collection.Unregister(Session);

		Assert.IsFalse(await done);
		Assert.IsFalse(await Call(collection, destroy));
	}

	/// <summary>The sender ended, or is being suspended: it does not stay until the other state machine has started.</summary>
	[TestMethod]
	public async Task SenderIsCancelled_WhileTheStateMachineIsBeingStarted_DoesNotWaitForTheStart()
	{
		var collection = new StateMachineCollection();
		collection.Register(Session);
		using var sender = new CancellationTokenSource();

		var done = collection.TryDispatch(Session, Event, sender.Token).AsTask();
		Assert.IsFalse(done.IsCompleted);

		sender.Cancel();

		// The start ends too, after the cancel: a sender that still waits for it gets the outcome of the start.
		collection.Unregister(Session);

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await done);
	}

	private static Task<bool> Call(StateMachineCollection collection, bool destroy) =>
		(destroy ? collection.TryDestroy(Session, reason: null) : collection.TryDispatch(Session, Event, CancellationToken.None)).AsTask();
}
