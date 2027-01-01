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

using Xtate.StateMachine;

namespace Xtate.Persistence;

/// <summary>
///     Keeps the delayed events of state machines that may not be in memory when the time of an event comes. A tree of
///     state machines hands its delayed events over before it is suspended. When the time of one has come, the scheduler
///     gives it to the host (<see cref="ReadDueEvents" />), which has the state machine send it and tells so
///     (<see cref="CompleteEvent" />). Several hosts may share one scheduler: it gives an event to the
///     host that has the tree in memory, or to one of them when the tree is suspended.
///     <para>
///         The calls of one host are taken in the order the host made them. <see cref="MachineEnded" /> tells what has
///         happened already: an implementation does not fail it.
///     </para>
/// </summary>
public interface ISuspendedEventScheduler
{
	/// <summary>
	///     The events for this host whose time has come, each one once, as they become due. The sequence ends when the host
	///     is suspended or gone. An event stays kept until <see cref="CompleteEvent" />: one that was not completed is given
	///     to the host that starts next, and to a host that reads again after a failure. When another host claims the tree
	///     meanwhile, a shared scheduler gives the event to that host, and the <see cref="DueEvent.Token" /> of the first
	///     one is cancelled.
	/// </summary>
	IAsyncEnumerable<DueEvent> ReadDueEvents();

	/// <summary>
	///     The event is with its state machine, or that machine ended: it is kept no longer. An event that was cancelled
	///     meanwhile is not kept already.
	/// </summary>
	ValueTask CompleteEvent(DueEvent dueEvent);

	/// <summary>
	///     The tree of the state machine of <paramref name="sessionId" /> is about to be suspended, and these events are
	///     not sent yet: from now on this scheduler says when they are due, also when the tree works on after all. They are
	///     added to the events the machine handed over before.
	/// </summary>
	/// <param name="sessionId">The session of the state machine that sends the events.</param>
	/// <param name="scheduledEvents">The delayed events the state machine hands over.</param>
	/// <exception cref="StateMachineInAnotherHostException">
	///     The tree is not in this host any more: the host that has it has its delayed events too.
	/// </exception>
	ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents);

	/// <summary>
	///     The state machine of <paramref name="sessionId" /> cancels the events it sent with <paramref name="sendId" />:
	///     those it handed over and that are not sent yet, if any, are dropped.
	/// </summary>
	ValueTask CancelEvent(SessionId sessionId, SendId sendId);

	/// <summary>
	///     The state machine of <paramref name="sessionId" /> ended: the events it handed over and that are not sent yet,
	///     if any, are not sent. An event that is left over anyway is dropped by the host when its time has come, since the
	///     directory does not know its machine any more.
	/// </summary>
	ValueTask MachineEnded(SessionId sessionId);
}
