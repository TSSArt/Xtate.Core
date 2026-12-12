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

namespace Xtate.Persistence.Services;

/// <summary>
///     The trees of the state machines in memory (<see cref="StateMachineTree" />): which tree a session belongs to. A
///     machine enters the tree of the machine that invoked it; a machine nobody invoked is the root of a new tree. A
///     session whose machine was suspended belongs to its tree until the tree ended; the session of a machine that ended
///     is released at once.
/// </summary>
[InstantiatedByIoC]
public class StateMachineTreeCollection
{
	private readonly ConcurrentDictionary<SessionId, StateMachineTree> _trees = new();

	public required Func<SessionId, ValueTask<StateMachineTree>> StateMachineTreeFactory { private get; [SetByIoC] init; }

	/// <summary>
	///     Puts the machine that is about to start into its tree. A session whose previous stay in memory is not over yet
	///     (its tree is still being suspended) waits for the end of that tree first.
	/// </summary>
	/// <param name="sessionId">The session of the machine.</param>
	/// <param name="parentSessionId">The session of the machine that invokes it, for an invoked one.</param>
	/// <exception cref="InvalidOperationException">The machine that invokes this one is in no tree.</exception>
	/// <exception cref="EventRefusedException">
	///     The host is being suspended, and the machine would be the root of a new tree: it is in no tree. A machine that
	///     is invoked meanwhile enters the tree of the machine that invokes it, and is suspended with it.
	/// </exception>
	internal async ValueTask<StateMachineTree> Enter(SessionId sessionId, SessionId? parentSessionId = null)
	{
		// The machine nobody invoked is the root of a new tree: it is in that tree already.
		var newTree = parentSessionId is null ? await StateMachineTreeFactory(sessionId).ConfigureAwait(false) : null;
		StateMachineTree? tree;
		var spinWait = new SpinWait();

		while (!TryEnter(sessionId, parentSessionId, newTree, out tree, out var previousStay))
		{
			if (previousStay.Contains(sessionId))
			{
				await previousStay.Ended.ConfigureAwait(false);
			}

			// The previous stay is over, or another one is just about to begin: the session is free, or taken, in a moment.
			spinWait.SpinOnce();
		}

		// A new tree is told to suspend only by the host, since nothing of it is built yet: a host that is suspended takes
		// no new tree. The tree ends as it began, and the session is free.
		if (newTree is { IsSuspendRequested: true })
		{
			await LeaveEnded(sessionId, static _ => default).ConfigureAwait(false);

			throw new EventRefusedException(Resources.Exception_HostIsBeingSuspended);
		}

		return tree;
	}

	/// <summary>
	///     The session is taken first, in one step: a session is in one tree at most. Then the machine enters the tree.
	/// </summary>
	private bool TryEnter(SessionId sessionId,
						  SessionId? parentSessionId,
						  StateMachineTree? newTree,
						  [NotNullWhen(true)] out StateMachineTree? tree,
						  [NotNullWhen(false)] out StateMachineTree? previousStay)
	{
		// Asked first: a start that fails below has taken no session, and leaves the previous stay alone.
		if (_trees.TryGetValue(sessionId, out previousStay))
		{
			tree = null;

			return false;
		}

		// The machine that invokes is in memory, so it has a tree. Without one this machine is not made the root of its own.
		tree = newTree ?? Find(parentSessionId!);

		Infra.NotNull(tree);

		while (!_trees.TryAdd(sessionId, tree))
		{
			if (_trees.TryGetValue(sessionId, out previousStay))
			{
				tree = null;

				return false;
			}
		}

		if (newTree is null && !tree.TryEnter(sessionId))
		{
			// The tree ended meanwhile, so the machine that invokes is not in memory any more.
			_trees.TryRemove(new KeyValuePair<SessionId, StateMachineTree>(sessionId, tree));

			Infra.Fail();
		}

		previousStay = null;

		return true;
	}

	/// <summary>
	///     The machine left the memory and stays suspended: its session belongs to its tree until the tree ended. When it
	///     was the last machine, <paramref name="treeEnded" /> tells the end of the tree where it has to be known.
	/// </summary>
	internal ValueTask LeaveSuspended(SessionId sessionId, Func<StateMachineTree, ValueTask> treeEnded) => Leave(sessionId, suspended: true, treeEnded);

	/// <summary>
	///     The machine ended and left the memory: its session is released at once. When it was the last machine,
	///     <paramref name="treeEnded" /> tells the end of the tree where it has to be known.
	/// </summary>
	internal ValueTask LeaveEnded(SessionId sessionId, Func<StateMachineTree, ValueTask> treeEnded) => Leave(sessionId, suspended: false, treeEnded);

	/// <summary>
	///     Only after <paramref name="treeEnded" />, whether it succeeded or not, the sessions of the suspended machines of
	///     the tree are released for a new stay: that stay is told after the end of this one.
	/// </summary>
	private async ValueTask Leave(SessionId sessionId, bool suspended, Func<StateMachineTree, ValueTask> treeEnded)
	{
		if (LeaveTree(sessionId, suspended) is not { } endedTree)
		{
			return;
		}

		try
		{
			await treeEnded(endedTree).ConfigureAwait(false);
		}
		finally
		{
			Release(endedTree);
		}
	}

	/// <returns>The tree, when it ended with this machine.</returns>
	private StateMachineTree? LeaveTree(SessionId sessionId, bool suspended)
	{
		if (Find(sessionId) is not { } tree)
		{
			return null;
		}

		var ended = suspended ? tree.LeaveSuspended(sessionId) : tree.LeaveEnded(sessionId);

		// The machine left its tree first: a new stay of the session finds no machine of the previous one there.
		if (!suspended)
		{
			Release(sessionId, tree);
		}

		if (ended)
		{
			return tree;
		}

		// The machine that left may have been the only one with work.
		tree.NoteActivity();

		return null;
	}

	/// <summary>
	///     The tree that ended is released: the sessions of its suspended machines are free for a new stay, and who waits
	///     for the end of the tree goes on.
	/// </summary>
	private void Release(StateMachineTree endedTree)
	{
		foreach (var session in endedTree.SuspendedSessions)
		{
			Release(session, endedTree);
		}

		endedTree.MarkEnded();
	}

	/// <summary>
	///     Completes when every tree that is in memory, or is just leaving it, ended and that is known where it has to be.
	/// </summary>
	internal Task WhenAllEnded()
	{
		HashSet<StateMachineTree> trees = [];

		foreach (var pair in _trees)
		{
			trees.Add(pair.Value);
		}

		return Task.WhenAll(trees.Select(static tree => tree.Ended));
	}

	/// <summary>The session is free again, unless a new stay has taken it already.</summary>
	private void Release(SessionId sessionId, StateMachineTree tree) => _trees.TryRemove(new KeyValuePair<SessionId, StateMachineTree>(sessionId, tree));

	/// <summary>
	///     Suspends the tree the session belongs to and waits until it ended. A session in no tree has nothing to suspend.
	/// </summary>
	internal ValueTask SuspendTree(SessionId sessionId)
	{
		if (Find(sessionId) is not { } tree)
		{
			return default;
		}

		tree.RequestSuspend();

		return new ValueTask(tree.Ended);
	}

	/// <summary>The tree of a session whose machine is in memory, which therefore is in one.</summary>
	internal StateMachineTree Get(SessionId sessionId)
	{
		var tree = Find(sessionId);

		Infra.NotNull(tree);

		return tree;
	}

	/// <summary>The tree the session belongs to, if it is in one.</summary>
	internal StateMachineTree? Find(SessionId sessionId) => _trees.TryGetValue(sessionId, out var tree) ? tree : null;
}
