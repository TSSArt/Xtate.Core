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

using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Persistence;

/// <summary>
///     Knows on which host each state machine is in memory, and which trees of state machines are suspended. Several
///     hosts may share one directory. A state machine that is not in memory is there again only when the root of its
///     tree is resumed.
///     <para>
///         The calls of one host are taken in the order the host made them. <see cref="MachineEnded" />,
///         <see cref="TreeSuspended" /> and <see cref="ResumeFailed" /> tell what has happened already: an implementation
///         does not fail them for a reason that passes, it repeats until the directory knows. The directory says where
///         the events go. What a state machine keeps is guarded by the storage the hosts share
///         (<see cref="IStorageProvider" />): it gives it only to the host that has the machine in memory.
///     </para>
/// </summary>
public interface IStateMachineDirectory
{
	/// <summary>
	///     The roots of the trees that this host resumes when it starts: a previous host left them before they finished their
	///     work. A tree that is suspended for having nothing to do is not among them: an event resumes it.
	/// </summary>
	ValueTask<IReadOnlyList<SessionId>> GetUnfinishedTrees();

	/// <summary>
	///     Claims the state machine of <paramref name="sessionId" />, in the tree of <paramref name="rootSessionId" />, for
	///     this host before it starts; it takes no event before this call returns. From now on the events for it come to
	///     this host, until <see cref="MachineEnded" />, <see cref="TreeSuspended" /> or <see cref="ResumeFailed" />. For
	///     the root itself this claims the tree: the call fails when the tree is in memory of another host, and the state
	///     machine is not started then.
	/// </summary>
	/// <exception cref="StateMachineInAnotherHostException">The tree of the root is in memory of another host.</exception>
	ValueTask Claim(SessionId rootSessionId, SessionId sessionId);

	/// <summary>
	///     The root of the tree the state machine of <paramref name="sessionId" /> belongs to, when the tree is suspended
	///     or in memory of this host: an event for a state machine that is not in memory needs that root resumed.
	/// </summary>
	/// <returns>The session of the root; <see langword="null" /> when the directory knows no state machine of the session.</returns>
	/// <exception cref="StateMachineInAnotherHostException">The tree is in memory of another host.</exception>
	ValueTask<SessionId?> FindRoot(SessionId sessionId);

	/// <summary>
	///     The state machine of <paramref name="sessionId" /> ended: it is in no host any more. When it is the root, its
	///     tree ended: a machine of the tree the directory still knows is forgotten with it. A host tells it also for a
	///     root that it found nothing kept of when it was to be resumed.
	/// </summary>
	ValueTask MachineEnded(SessionId sessionId);

	/// <summary>
	///     The root state machine of <paramref name="rootSessionId" />, claimed with <see cref="Claim" />, could not be
	///     resumed: its tree is not in memory of this host, and is suspended as it was before.
	/// </summary>
	ValueTask ResumeFailed(SessionId rootSessionId);

	/// <summary>
	///     The tree of <paramref name="rootSessionId" /> left the memory of this host with these state machines suspended.
	///     An event for any of them needs the root resumed first, in any host.
	/// </summary>
	/// <param name="rootSessionId">The session of the root state machine of the tree.</param>
	/// <param name="sessionIds">
	///     The sessions of the state machines that were suspended. A directory that knows the claims of the tree may not
	///     need them; one that only learns of the suspended machines here does.
	/// </param>
	/// <param name="idle">
	///     <see langword="true" /> when the tree was suspended for having nothing to do. Otherwise, it was told to suspend,
	///     ready or not: its state machines may have events in their queues that they did not handle.
	/// </param>
	ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle);
}
