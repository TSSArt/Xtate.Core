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

using Xtate.IoC;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.Persistence.Services;

/// <summary>
///     The directory of a host that shares its state machines with no other host: the host is its own
///     <see cref="IStateMachineDirectory" />. It keeps in the storage of the host which state machines there are and
///     which trees are suspended, so that outlives the process.
///     <para>
///         When the host starts, the trees that were not suspended for having nothing to do are resumed: they were told
///         to suspend, ready or not, or were in memory when the process ended. A tree that was idle is resumed by an
///         event for one of its state machines.
///     </para>
///     <para>
///         What has happened already (<see cref="MachineEnded" />, <see cref="TreeSuspended" />,
///         <see cref="ResumeFailed" />) is written down again after a second when the storage fails, until it is kept
///         or the directory is disposed. The calls after it wait for it: the records stay in the order of the calls.
///         <see cref="FindRoot" /> does not wait: it answers from what is kept already.
///     </para>
/// </summary>
[InstantiatedByIoC]
public class LocalStateMachineDirectory : IStateMachineDirectory, IAsyncInitialization, IDisposable
{
	private const int ResumeFailedEventId = 15001;

	private const int WriteFailedEventId = 15002;

	private const int RootKey = 1;

	private const int SessionKey = 2;

	private const int IdleKey = 3;

	private const int WrittenAtLastEventId = 15003;

	private const int RestoredEventId = 15004;

	/// <summary>
	///     A write that keeps failing is repeated each second; it is said at the first failure, and then once in this
	///     many attempts.
	/// </summary>
	private const int FailureRecordEveryAttempts = 60;

	/// <summary>How long the directory waits before it writes down again what the storage failed to keep.</summary>
	private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

	/// <summary>Cancelled when the directory is disposed: what is not written down yet is given up.</summary>
	private readonly CancellationTokenSource _disposed = new();

	private readonly AsyncInit<LocalStateMachineDirectory> _init = new(directory => directory.Init());

	/// <summary>Held by every call: the records are written in the order of the calls.</summary>
	private readonly SemaphoreSlim _lock = new(initialCount: 1, maxCount: 1);

	/// <summary>Made with <see cref="Storage" />, which is always set.</summary>
	private readonly RecordLog _log = null!;

	/// <summary>
	///     The root of the tree of every state machine that is in memory or suspended. Locked while it is read or
	///     changed: <see cref="FindRoot" /> does not hold <see cref="_lock" />.
	/// </summary>
	private readonly Dictionary<SessionId, SessionId> _roots = [];

	/// <summary>The trees by their roots.</summary>
	private readonly Dictionary<SessionId, Tree> _trees = [];

	public required ITransactionalStorage Storage
	{
		[SetByIoC] init => _log = new RecordLog(value);
	}

	public required Deferred<IOnDemandStateMachineScopeManager> ScopeManager { private get; [SetByIoC] init; }

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required ILogger<LocalStateMachineDirectory> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_init);

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IStateMachineDirectory

	public async ValueTask Claim(SessionId rootSessionId, SessionId sessionId)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			AppendClaimed(rootSessionId, sessionId);

			await _log.Commit().ConfigureAwait(false);

			ApplyClaimed(rootSessionId, sessionId);
		}
		finally
		{
			_lock.Release();
		}
	}

	public ValueTask<SessionId?> FindRoot(SessionId sessionId)
	{
		lock (_roots)
		{
			return new ValueTask<SessionId?>(_roots.TryGetValue(sessionId, out var rootSessionId) ? rootSessionId : null);
		}
	}

	public async ValueTask MachineEnded(SessionId sessionId)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			await CommitUntilKept(operation: @"machine ended", sessionId, () => NewRecord(RecordType.Ended).AddId(SessionKey, sessionId)).ConfigureAwait(false);

			ApplyEnded(sessionId);
		}
		finally
		{
			_lock.Release();
		}
	}

	public async ValueTask ResumeFailed(SessionId rootSessionId)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			await CommitUntilKept(operation: @"resume failed", rootSessionId, () => NewRecord(RecordType.ResumeFailed).AddId(RootKey, rootSessionId)).ConfigureAwait(false);

			ApplyResumeFailed(rootSessionId);
		}
		finally
		{
			_lock.Release();
		}
	}

	public async ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle)
	{
		await _lock.WaitAsync().ConfigureAwait(false);

		try
		{
			await CommitUntilKept(operation: @"tree suspended", rootSessionId, () => AppendSuspended(rootSessionId, idle)).ConfigureAwait(false);

			ApplySuspended(rootSessionId, idle);
		}
		finally
		{
			_lock.Release();
		}
	}

#endregion

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			// Cancelled, not disposed: a write that is being retried still reads the token and ends as cancelled. A source
			// without a timer holds nothing to release.
			_disposed.Cancel();
		}
	}

	private async ValueTask Init()
	{
		foreach (var (_, type, record) in _log.Read())
		{
			switch ((RecordType)type)
			{
				case RecordType.Claimed:
					ApplyClaimed(GetSessionId(record, RootKey), GetSessionId(record, SessionKey));

					break;

				case RecordType.Ended:
					ApplyEnded(GetSessionId(record, SessionKey));

					break;

				case RecordType.Suspended:
					ApplySuspended(GetSessionId(record, RootKey), record.TryGet(IdleKey, out bool idle) && idle);

					break;

				case RecordType.ResumeFailed:
					ApplyResumeFailed(GetSessionId(record, RootKey));

					break;

				default:
					throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}
		}

		// A tree that was in memory when the process ended did not finish its work, as one that was told to suspend.
		List<SessionId> resumed = [.. from pair in _trees where pair.Value.ResumesAtStart select pair.Key];

		// Only what is known now is written, in place of every record that was written: a claim of each machine of a
		// tree, and how the tree is suspended.
		await _log.Compact(
					  _trees.Values.Sum(static tree => tree.Members.Count + 1), () =>
																				{
																					foreach (var pair in _trees)
																					{
																						foreach (var member in pair.Value.Members)
																						{
																							AppendClaimed(pair.Key, member);
																						}

																						AppendSuspended(pair.Key, pair.Value.Idle);
																					}
																				})
				  .ConfigureAwait(false);

		if (Logger.IsEnabled(Level.Info))
		{
			var known = _trees.Count;
			var suspended = known - resumed.Count;

			await Logger.Write(
							Level.Info, RestoredEventId,
							$@"Directory of state machines is restored. Trees: [{known:@trees}], ResumedAtStart: [{resumed.Count:@resumed}], LeftSuspended: [{suspended:@suspended}].")
						.ConfigureAwait(false);
		}

		if (resumed.Count > 0)
		{
			Resume(resumed).Forget(TaskMonitor);
		}
	}

	private async Task Resume(List<SessionId> rootSessionIds)
	{
		var scopeManager = await ScopeManager().ConfigureAwait(false);

		foreach (var rootSessionId in rootSessionIds)
		{
			try
			{
				await scopeManager.ResumeTree(rootSessionId).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				// The tree stays suspended: an event for one of its state machines tries again. A failed resume is reported
				// where it failed (OnDemandStateMachineScopeManager); what is refused there is only noted here.
				if (Logger.IsEnabled(Level.Debug))
				{
					await Logger.Write(Level.Debug, ResumeFailedEventId, $@"Tree stays suspended: it is not resumed at start. RootSessionId: [{rootSessionId:@rootSessionId}].", ex)
								.ConfigureAwait(false);
				}
			}
		}
	}

	private Bucket NewRecord(RecordType type) => _log.Append((int)type);

	private void AppendClaimed(SessionId rootSessionId, SessionId sessionId)
	{
		var record = NewRecord(RecordType.Claimed);
		record.AddId(RootKey, rootSessionId);
		record.AddId(SessionKey, sessionId);
	}

	private void AppendSuspended(SessionId rootSessionId, bool idle)
	{
		var record = NewRecord(RecordType.Suspended);
		record.AddId(RootKey, rootSessionId);
		record.Add(IdleKey, idle);
	}

	/// <summary>
	///     Writes the records of what has happened already and commits them; when the storage fails, it writes them again
	///     after <see cref="RetryDelay" />, until they are kept or the directory is disposed.
	/// </summary>
	/// <exception cref="OperationCanceledException">The directory was disposed before the records were kept.</exception>
	private async ValueTask CommitUntilKept(string operation, SessionId sessionId, Action write)
	{
		var attempts = 0;

		while (true)
		{
			write();

			try
			{
				await _log.Commit().ConfigureAwait(false);

				if (attempts > 0 && Logger.IsEnabled(Level.Info))
				{
					await Logger.Write(
									Level.Info, WrittenAtLastEventId,
									$@"State of state machines is written down at last. Operation: [{operation:@operation}], SessionId: [{sessionId:@sessionId}], Attempts: [{attempts + 1:@attempts}].")
								.ConfigureAwait(false);
				}

				return;
			}
			catch (Exception ex) when (!_disposed.IsCancellationRequested)
			{
				attempts++;

				if ((attempts == 1 || attempts % FailureRecordEveryAttempts == 0) && Logger.IsEnabled(Level.Warning))
				{
					await Logger.Write(
									Level.Warning,
									WriteFailedEventId,
									$@"Error on writing down the state of state machines. Trying again. Operation: [{operation:@operation}], SessionId: [{sessionId:@sessionId}], Attempts: [{attempts:@attempts}].",
									ex)
								.ConfigureAwait(false);
				}
			}

			await Task.Delay(RetryDelay, TimeProvider, _disposed.Token).ConfigureAwait(false);
		}
	}

	private void ApplyClaimed(SessionId rootSessionId, SessionId sessionId)
	{
		lock (_roots)
		{
			_roots[sessionId] = rootSessionId;
		}

		if (!_trees.TryGetValue(rootSessionId, out var tree))
		{
			tree = new Tree(rootSessionId);
			_trees.Add(rootSessionId, tree);
		}

		tree.Claimed(sessionId);
	}

	/// <summary>The machine ended. When it is the root, its tree ended: no machine of it is known any more.</summary>
	private void ApplyEnded(SessionId sessionId)
	{
		lock (_roots)
		{
			if (!_roots.TryGetValue(sessionId, out var rootSessionId) || !_trees.TryGetValue(rootSessionId, out var tree))
			{
				return;
			}

			if (!tree.Ended(sessionId))
			{
				_roots.Remove(sessionId);

				return;
			}

			_trees.Remove(tree.Root);

			foreach (var member in tree.Members)
			{
				_roots.Remove(member);
			}
		}
	}

	private void ApplySuspended(SessionId rootSessionId, bool idle)
	{
		if (_trees.TryGetValue(rootSessionId, out var tree))
		{
			tree.Suspended(idle);
		}
	}

	private void ApplyResumeFailed(SessionId rootSessionId)
	{
		if (_trees.TryGetValue(rootSessionId, out var tree))
		{
			tree.ResumeFailed();
		}
	}

	private static SessionId GetSessionId(Bucket record, int key) => record.GetSessionId(key) ?? throw new PersistenceException(Resources.Exception_IncorrectDataFormat);

	/// <summary>A tree of state machines the directory knows: its machines, and whether it waits for an event.</summary>
	/// <param name="root">The session of the root state machine.</param>
	private sealed class Tree(SessionId root)
	{
		private readonly HashSet<SessionId> _members = [];

		/// <summary>What <see cref="Idle" /> was before the root was claimed last: a tree that failed to resume is that again.</summary>
		private bool _idleBefore;

		public SessionId Root => root;

		/// <summary>The sessions of the machines of the tree, the root among them.</summary>
		public IReadOnlyCollection<SessionId> Members => _members;

		/// <summary>
		///     Whether the tree was suspended for having nothing to do: an event for one of its state machines resumes it.
		/// </summary>
		public bool Idle { get; private set; }

		/// <summary>
		///     Whether the host that starts resumes the tree: it was in memory when the process ended, or was suspended ready
		///     or not, so it did not finish its work.
		/// </summary>
		public bool ResumesAtStart => !Idle;

		/// <summary>The machine starts in the tree. When it is the root, the tree is in memory again.</summary>
		public void Claimed(SessionId sessionId)
		{
			_members.Add(sessionId);

			if (sessionId == root)
			{
				_idleBefore = Idle;
				Idle = false;
			}
		}

		/// <summary>The machine ended: it is not in the tree any more.</summary>
		/// <returns><see langword="true" /> when it is the root: the whole tree ended, its machines are still listed.</returns>
		public bool Ended(SessionId sessionId)
		{
			if (sessionId == root)
			{
				return true;
			}

			_members.Remove(sessionId);

			return false;
		}

		public void Suspended(bool idle) => Idle = idle;

		/// <summary>The tree is suspended as it was before the resume.</summary>
		public void ResumeFailed() => Idle = _idleBefore;
	}

	private enum RecordType
	{
		Claimed = 1,

		Ended = 2,

		Suspended = 3,

		ResumeFailed = 4
	}
}
