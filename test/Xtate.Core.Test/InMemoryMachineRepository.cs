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
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test;

/// <summary>
///     The central repository of state machines, kept in the memory of the test: the directory and the scheduler that
///     several hosts share, and the check of who writes to their storage. It has the rules a central service has to keep,
///     and nothing of its network.
///     <para>
///         A tree is registered at the address of the host that claimed it last, until that host gives it up. A host that
///         is silent for <see cref="HostTimeout" /> keeps its trees until another one claims them. What a host writes,
///         removes or tells counts only while the tree is registered at its address.
///     </para>
/// </summary>
internal sealed class InMemoryMachineRepository(TimeProvider timeProvider)
{
	/// <summary>A host that is silent for so long is lost: its trees go to the other hosts.</summary>
	public static readonly TimeSpan HostTimeout = TimeSpan.FromSeconds(30);

	/// <summary>
	///     A host that could not resume a tree gets its due events again only after this time: another host may do
	///     better.
	/// </summary>
	private static readonly TimeSpan FailedHostDelay = TimeSpan.FromMinutes(1);

	/// <summary>All that ever connected.</summary>
	private readonly List<Connection> _connections = [];

	/// <summary>The delayed events that were taken over and are not completed.</summary>
	private readonly List<KeptEvent> _events = [];

	/// <summary>The hosts that are silent, by their address, and when they are lost.</summary>
	private readonly Dictionary<Uri, ITimer> _silent = [];

	/// <summary>The tree of every state machine that is known. Also the lock of everything here.</summary>
	private readonly Dictionary<SessionId, Tree> _trees = [];

	private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private TimeProvider TimeProvider => timeProvider;

	/// <summary>
	///     A host that starts. The trees registered at its address are of an earlier host there: they are given to this one
	///     first.
	/// </summary>
	/// <param name="hostUris">The addresses at which it takes events. The first one tells the host from the others.</param>
	public Connection Connect(params Uri[] hostUris)
	{
		var connection = new Connection(this, hostUris);

		lock (_trees)
		{
			foreach (var earlier in _connections.Where(earlier => earlier.Address == connection.Address))
			{
				TakeBackTrees(earlier);
				TakeBackEvents(earlier);
			}

			_connections.Add(connection);
			Heard(connection.Address);
		}

		return connection;
	}

	/// <summary>Completes when the tree is in memory of the host; <see langword="null" />: of none.</summary>
	public Task WaitForOwner(SessionId rootSessionId, Connection? connection) =>
		WhenFound(() => _trees.TryGetValue(rootSessionId, out var tree) && tree.Owner == connection?.Address ? tree : null, CancellationToken.None);

	/// <summary>Completes when the host, and not an earlier one at its address, claimed the tree.</summary>
	public Task WaitForClaim(SessionId rootSessionId, Connection connection) =>
		WhenFound(() => _trees.TryGetValue(rootSessionId, out var tree) && tree.Owner == connection.Address && connection.Has(tree) ? tree : null, CancellationToken.None);

	/// <summary>Completes when the host could not resume the tree.</summary>
	public Task WaitForFailure(SessionId rootSessionId, Connection connection) =>
		WhenFound(() => _trees.TryGetValue(rootSessionId, out var tree) && tree.FailedIn.ContainsKey(connection) ? tree : null, CancellationToken.None);

	/// <summary>Completes when no delayed event is kept.</summary>
	public Task WaitForNoEvents() => WhenFound(() => _events.Count == 0 ? _events : null, CancellationToken.None);

	/// <summary>Waits until <paramref name="find" />, which runs under the lock, gives something.</summary>
	private async Task<T> WhenFound<T>(Func<T?> find, CancellationToken token) where T : class
	{
		while (true)
		{
			Task changed;

			lock (_trees)
			{
				if (find() is { } found)
				{
					return found;
				}

				changed = _changed.Task;
			}

			await changed.WaitAsync(token);
		}
	}

	/// <summary>Called under the lock.</summary>
	private void Changed()
	{
		_changed.TrySetResult();
		_changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
	}

	private void Wake()
	{
		lock (_trees)
		{
			Changed();
		}
	}

	/// <summary>
	///     Called under the lock. The tree leaves its host or gets a new one: an event for it that another host was given
	///     and did not complete is given again.
	/// </summary>
	private void SetOwner(Tree tree, Uri? owner)
	{
		foreach (var keptEvent in _events.Where(keptEvent => IsIn(tree, keptEvent.SessionId) && keptEvent.GivenTo?.Address != (owner ?? tree.Owner)))
		{
			keptEvent.TakeBack();
		}

		tree.Owner = owner;
		tree.IsOwnerLost = false;
		tree.OfferedTo = null;
		Changed();
	}

	private bool IsIn(Tree tree, SessionId sessionId) => _trees.TryGetValue(sessionId, out var found) && found == tree;

	private async IAsyncEnumerable<SessionId> ReadLostTrees(Connection connection, [EnumeratorCancellation] CancellationToken token = default)
	{
		while (true)
		{
			yield return await WhenFound(connection.TakeLostTree, token);
		}
	}

	private async IAsyncEnumerable<SessionId> ReadUnfinishedTrees(Connection connection, [EnumeratorCancellation] CancellationToken token = default)
	{
		try
		{
			while (true)
			{
				yield return (await WhenFound(() => OfferUnfinishedTree(connection), token)).Root;
			}
		}
		finally
		{
			lock (_trees)
			{
				TakeBackTrees(connection);
			}
		}
	}

	private Tree? OfferUnfinishedTree(Connection connection)
	{
		if (!connection.IsAlive || (_trees.Values.FirstOrDefault(tree => tree.IsMissingIn(connection)) ?? _trees.Values.FirstOrDefault(tree => tree.CanBeOfferedTo(connection))) is not { } unfinished)
		{
			return null;
		}

		unfinished.OfferedTo = connection;

		return unfinished;
	}

	private void TakeBackTrees(Connection connection)
	{
		foreach (var tree in _trees.Values.Where(tree => tree.OfferedTo == connection))
		{
			tree.OfferedTo = null;
		}

		Changed();
	}

	private async IAsyncEnumerable<DueEvent> ReadDueEvents(Connection connection, [EnumeratorCancellation] CancellationToken token = default)
	{
		try
		{
			while (true)
			{
				yield return await WhenFound(() => GiveDueEvent(connection), token);
			}
		}
		finally
		{
			lock (_trees)
			{
				TakeBackEvents(connection);
			}
		}
	}

	private DueEvent? GiveDueEvent(Connection connection)
	{
		var now = timeProvider.GetUtcNow();

		return connection.IsAlive
			? _events.Find(keptEvent => keptEvent.GivenTo is null && keptEvent.Event.FireOn <= now.UtcDateTime && CanGet(keptEvent.SessionId))?.GiveTo(connection)
			: null;

		bool CanGet(SessionId sessionId) =>
			!_trees.TryGetValue(sessionId, out var tree)
			|| tree.Owner == connection.Address
			|| (tree.IsFree && !(tree.FailedIn.TryGetValue(connection, out var failedAt) && now < failedAt + FailedHostDelay));
	}

	private void TakeBackEvents(Connection connection)
	{
		foreach (var keptEvent in _events.Where(keptEvent => keptEvent.GivenTo == connection))
		{
			keptEvent.TakeBack();
		}

		Changed();
	}

	private void RemoveEvents(Predicate<KeptEvent> condition)
	{
		foreach (var keptEvent in _events.FindAll(condition))
		{
			_events.Remove(keptEvent);
			keptEvent.Dispose();
		}

		Changed();
	}

	/// <summary>Called under the lock. The host at the address is there: what is registered there is its own.</summary>
	private void Heard(Uri address)
	{
		if (_silent.TryGetValue(address, out var timeout))
		{
			timeout.Dispose();
			_silent.Remove(address);
		}

		foreach (var tree in _trees.Values.Where(tree => tree.Owner == address))
		{
			tree.IsOwnerLost = false;
		}

		Changed();
	}

	/// <summary>The host was silent for too long: any host may take what it has.</summary>
	private void Release(Connection connection)
	{
		lock (_trees)
		{
			// It may be back just now.
			if (!_silent.ContainsKey(connection.Address))
			{
				return;
			}

			foreach (var tree in _trees.Values.Where(tree => tree.Owner == connection.Address))
			{
				tree.IsOwnerLost = true;
				tree.Unfinished = true;
			}

			TakeBackTrees(connection);
			TakeBackEvents(connection);
		}
	}

	/// <summary>One host, from its start to its end.</summary>
	public sealed class Connection(InMemoryMachineRepository repository, Uri[] hostUris) : IStateMachineDirectory, ISuspendedEventScheduler
	{
		/// <summary>
		///     What the host itself knows: the trees it claimed and did not give up, whether the repository heard of that or
		///     not.
		/// </summary>
		private readonly HashSet<SessionId> _claimed = [];

		/// <summary>The trees the host was told it lost. It has them until it tells that they left.</summary>
		private readonly HashSet<SessionId> _told = [];

		/// <summary>Tells the host from the others. Another start of the host has the same.</summary>
		public Uri Address { get; } = hostUris.Length > 0 ? hostUris[0] : new Uri("urn:host:" + Guid.NewGuid().ToString("N"));

		/// <summary>Whether the host is told that it lost a tree. Otherwise it learns of that when it writes.</summary>
		public bool TellsOfLostTrees { get; set; } = true;

		/// <summary>The repository and the host reach each other.</summary>
		public bool IsAlive { get; private set; } = true;

		private Uri[] HostUris => hostUris;

	#region Interface IStateMachineDirectory

		public IAsyncEnumerable<SessionId> ReadUnfinishedTrees() => repository.ReadUnfinishedTrees(this);

		public IAsyncEnumerable<SessionId> ReadLostTrees() => repository.ReadLostTrees(this);

		public ValueTask<bool> Claim(SessionId rootSessionId, SessionId sessionId)
		{
			lock (repository._trees)
			{
				Reach();

				var isKnown = repository._trees.TryGetValue(rootSessionId, out var tree);

				if (tree is null)
				{
					tree = rootSessionId == sessionId ? new Tree(rootSessionId) : throw new InvalidOperationException("The tree of the state machine is not known.");
				}

				ThrowIfInAnotherHost(tree);

				if (rootSessionId == sessionId)
				{
					// A host that cannot resume the tree leaves it where it was.
					tree.LostOwner = tree.IsOwnerLost && tree.Owner != Address ? tree.Owner : null;
					repository.SetOwner(tree, Address);
					_claimed.Add(rootSessionId);
					_told.Remove(rootSessionId);
				}
				else if (tree.Owner != Address)
				{
					throw new InvalidOperationException("The tree of the state machine is not in this host.");
				}

				repository._trees[sessionId] = tree;
				repository.Changed();

				return new ValueTask<bool>(isKnown);
			}
		}

		public ValueTask<SessionId?> FindRoot(SessionId sessionId)
		{
			lock (repository._trees)
			{
				Reach();

				if (!repository._trees.TryGetValue(sessionId, out var tree))
				{
					return default;
				}

				ThrowIfInAnotherHost(tree);

				return new ValueTask<SessionId?>(tree.Root);
			}
		}

		/// <summary>
		///     Also when the host found nothing kept, another one may find the tree. A due event of the tree that was given to
		///     this host is free again.
		/// </summary>
		public ValueTask ResumeFailed(SessionId rootSessionId, bool nothingKept)
		{
			lock (repository._trees)
			{
				_claimed.Remove(rootSessionId);
				_told.Remove(rootSessionId);

				if (OwnTree(rootSessionId) is { } tree)
				{
					tree.FailedIn[this] = repository.TimeProvider.GetUtcNow();
					repository.TimeProvider.CreateTimer(_ => repository.Wake(), state: null, FailedHostDelay, Timeout.InfiniteTimeSpan);

					foreach (var keptEvent in repository._events.Where(keptEvent => repository.IsIn(tree, keptEvent.SessionId)))
					{
						keptEvent.TakeBack();
					}

					var lostOwner = tree.LostOwner;
					tree.LostOwner = null;
					repository.SetOwner(tree, lostOwner);
					tree.IsOwnerLost = lostOwner is not null && repository._silent.ContainsKey(lostOwner);
				}

				repository.Changed();
			}

			return default;
		}

		public ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle)
		{
			lock (repository._trees)
			{
				_claimed.Remove(rootSessionId);
				_told.Remove(rootSessionId);

				if (OwnTree(rootSessionId) is { } tree)
				{
					tree.Unfinished = !idle;
					tree.FailedIn.Clear();
					tree.LostOwner = null;
					repository.SetOwner(tree, owner: null);
				}

				repository.Changed();
			}

			return default;
		}

		ValueTask IStateMachineDirectory.MachineEnded(SessionId sessionId)
		{
			lock (repository._trees)
			{
				_claimed.Remove(sessionId);
				_told.Remove(sessionId);

				if (IsHeard(sessionId) && repository._trees.TryGetValue(sessionId, out var tree))
				{
					SessionId[] ended = tree.Root == sessionId ? [.. from pair in repository._trees where pair.Value == tree select pair.Key] : [sessionId];

					foreach (var endedSessionId in ended)
					{
						repository._trees.Remove(endedSessionId);
					}

					repository.Changed();
				}
			}

			return default;
		}

	#endregion

	#region Interface ISuspendedEventScheduler

		public IAsyncEnumerable<DueEvent> ReadDueEvents() => repository.ReadDueEvents(this);

		public ValueTask CompleteEvent(DueEvent dueEvent)
		{
			lock (repository._trees)
			{
				// An event that was given to another host meanwhile is that one's to complete.
				if (IsAlive)
				{
					repository.RemoveEvents(keptEvent => keptEvent.IsGivenAs(dueEvent));
				}
			}

			return default;
		}

		public ValueTask TakeOver(SessionId sessionId, IReadOnlyList<PersistedScheduledEvent> scheduledEvents)
		{
			lock (repository._trees)
			{
				Reach();

				if (!repository._trees.TryGetValue(sessionId, out var tree) || tree.Owner != Address)
				{
					throw new StateMachineInAnotherHostException(message: "The state machine is not in this host.", UrisOf(tree?.Owner));
				}

				foreach (var scheduledEvent in scheduledEvents)
				{
					repository._events.Add(new KeptEvent(repository, sessionId, scheduledEvent));
				}

				repository.Changed();
			}

			return default;
		}

		public ValueTask CancelEvent(SessionId sessionId, SendId sendId)
		{
			lock (repository._trees)
			{
				if (IsHeard(sessionId))
				{
					repository.RemoveEvents(keptEvent => keptEvent.SessionId == sessionId && keptEvent.Event.SendId == sendId);
				}
			}

			return default;
		}

		ValueTask ISuspendedEventScheduler.MachineEnded(SessionId sessionId)
		{
			lock (repository._trees)
			{
				if (IsHeard(sessionId))
				{
					repository.RemoveEvents(keptEvent => keptEvent.SessionId == sessionId);
				}
			}

			return default;
		}

	#endregion

		/// <summary>
		///     The host and the repository do not reach each other from now on, as when the process of the host died. After
		///     <see cref="HostTimeout" /> the host is lost.
		/// </summary>
		public void Lose()
		{
			lock (repository._trees)
			{
				IsAlive = false;
				repository._silent[Address] = repository.TimeProvider.CreateTimer(_ => repository.Release(this), state: null, HostTimeout, Timeout.InfiniteTimeSpan);
			}
		}

		/// <summary>The host and the repository reach each other again: the process of the host ran all the time.</summary>
		public void Restore()
		{
			lock (repository._trees)
			{
				IsAlive = true;
				repository.TakeBackTrees(this);
				repository.TakeBackEvents(this);
				repository.Heard(Address);
			}
		}

		/// <summary>Called under the lock. The host has the tree in memory, as far as it knows.</summary>
		public bool Has(Tree tree) => _claimed.Contains(tree.Root);

		/// <summary>Called under the lock.</summary>
		/// <returns>The root of a tree that the host has in memory and that is not registered at its address, once.</returns>
		public SessionId? TakeLostTree()
		{
			if (!IsAlive || !TellsOfLostTrees ||
				_claimed.FirstOrDefault(root => !_told.Contains(root) && (!repository._trees.TryGetValue(root, out var tree) || tree.Owner != Address)) is not { } lost)
			{
				return null;
			}

			_told.Add(lost);

			return lost;
		}

		/// <summary>The storage takes what a state machine keeps only from the host the machine is registered at.</summary>
		/// <exception cref="StorageLockedException">The state machine is not registered at the address of this host.</exception>
		public void ThrowIfLocked(string? partition)
		{
			if (partition is null || !partition.StartsWith(value: "sm-", StringComparison.Ordinal))
			{
				return;
			}

			lock (repository._trees)
			{
				Reach();

				if (!repository._trees.TryGetValue(SessionId.FromString(partition["sm-".Length..]), out var tree) || tree.Owner != Address)
				{
					throw new StorageLockedException(message: "The state machine is not in this host.", tree?.Owner);
				}
			}
		}

		private void Reach()
		{
			if (!IsAlive)
			{
				throw new InvalidOperationException("The repository cannot be reached.");
			}
		}

		private void ThrowIfInAnotherHost(Tree tree)
		{
			if (!tree.IsFree && tree.Owner != Address)
			{
				throw new StateMachineInAnotherHostException(message: "The state machine is in memory of another host.", UrisOf(tree.Owner));
			}
		}

		private Uri[] UrisOf(Uri? address) => repository._connections.FindLast(connection => connection.Address == address)?.HostUris ?? [];

		/// <summary>What the host tells about the state machine counts: it is registered here, or not at all.</summary>
		private bool IsHeard(SessionId sessionId) => IsAlive && (!repository._trees.TryGetValue(sessionId, out var tree) || tree.Owner == Address);

		private Tree? OwnTree(SessionId rootSessionId) => IsAlive && repository._trees.TryGetValue(rootSessionId, out var tree) && tree.Owner == Address ? tree : null;
	}

	public sealed class Tree(SessionId root)
	{
		public SessionId Root => root;

		/// <summary>The address of the host that claimed the tree last and did not give it up.</summary>
		public Uri? Owner { get; set; }

		/// <summary>The host was silent for too long: another one may claim the tree. Until then it is still its own.</summary>
		public bool IsOwnerLost { get; set; }

		/// <summary>The lost host the tree was claimed from: it has it again when the claiming one cannot resume it.</summary>
		public Uri? LostOwner { get; set; }

		/// <summary>Any host may claim the tree.</summary>
		public bool IsFree => Owner is null || IsOwnerLost;

		/// <summary>The host that was told to resume the tree and did not claim it yet.</summary>
		public Connection? OfferedTo { get; set; }

		/// <summary>The tree left the memory before it finished its work: a host resumes it without an event.</summary>
		public bool Unfinished { get; set; }

		/// <summary>
		///     The hosts that could not resume the tree, and when: it is not offered to them again, an event may still resume it
		///     there.
		/// </summary>
		public Dictionary<Connection, DateTimeOffset> FailedIn { get; } = [];

		public bool CanBeOfferedTo(Connection connection) => Unfinished && IsFree && OfferedTo is null && !FailedIn.ContainsKey(connection) && !connection.Has(this);

		/// <summary>
		///     The tree is registered at the address of the host, which does not have it: the host was started again, or left
		///     the tree while the repository did not hear it.
		/// </summary>
		public bool IsMissingIn(Connection connection) => Owner == connection.Address && OfferedTo is null && !connection.Has(this);
	}

	private sealed class KeptEvent : IDisposable
	{
		private readonly ITimer _due;

		private DueEvent? _dueEvent;

		private CancellationTokenSource? _given;

		public KeptEvent(InMemoryMachineRepository repository, SessionId sessionId, PersistedScheduledEvent scheduledEvent)
		{
			SessionId = sessionId;

			// The scheduler of the machine ends the event it handed over: this is a copy.
			var bucket = new Bucket(new InMemoryStorage(false));
			scheduledEvent.Store(bucket);
			Event = new PersistedScheduledEvent(bucket);

			var delay = Event.FireOn - repository.TimeProvider.GetUtcNow().UtcDateTime;
			_due = repository.TimeProvider.CreateTimer(_ => repository.Wake(), state: null, delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
		}

		public SessionId SessionId { get; }

		public PersistedScheduledEvent Event { get; }

		public Connection? GivenTo { get; private set; }

	#region Interface IDisposable

		public void Dispose()
		{
			_due.Dispose();
			TakeBack();
		}

	#endregion

		public bool IsGivenAs(DueEvent dueEvent) => ReferenceEquals(_dueEvent, dueEvent);

		public DueEvent GiveTo(Connection connection)
		{
			GivenTo = connection;
			_given = new CancellationTokenSource();
			_dueEvent = new DueEvent(SessionId, Event, _given.Token);

			return _dueEvent;
		}

		public void TakeBack()
		{
			// Not disposed: the host may still link its token to it.
			_given?.Cancel();
			_given = null;
			_dueEvent = null;
			GivenTo = null;
		}
	}
}
