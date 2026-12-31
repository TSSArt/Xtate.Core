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

using System.IO;
using Xtate.Core.Test.DevTests;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class LocalStateMachineDirectoryTest
{
	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	[TestMethod]
	public async Task TreeResumedManyTimes_KeepsOnlyWhatIsTrueAfterTheHostStartsAgain()
	{
		var root = SessionId.FromString("root");
		var child = SessionId.FromString("child");

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			await directory.Claim(root, root);
			await directory.Claim(root, child);

			for (var i = 0; i < 5; i++)
			{
				await directory.TreeSuspended(root, [root, child], idle: true);
				await directory.Claim(root, root);
			}

			await directory.TreeSuspended(root, [root, child], idle: true);
		}

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			Assert.AreEqual(root, await directory.FindRoot(child));
		}

		// Two machines that are known and one tree that is suspended for having nothing to do.
		Assert.AreEqual(expected: 3, await CountRecords());
	}

	[TestMethod]
	public async Task InvokedMachineThatEnded_IsNotInItsTreeAfterTheHostStartsAgain()
	{
		var root = SessionId.FromString("root");
		var child = SessionId.FromString("child");

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			await directory.Claim(root, root);
			await directory.Claim(root, child);
			await directory.MachineEnded(child);
			await directory.TreeSuspended(root, [root], idle: true);
		}

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			Assert.AreEqual(root, await directory.FindRoot(root));
			Assert.IsNull(await directory.FindRoot(child));
		}

		// The root and its tree, which is suspended for having nothing to do.
		Assert.AreEqual(expected: 2, await CountRecords());
	}

	[TestMethod]
	public async Task IdleTreeWhoseResumeFailed_IsNotUnfinishedWhenTheHostStartsAgain()
	{
		var root = SessionId.FromString("root");

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			await directory.Claim(root, root);
			await directory.TreeSuspended(root, [root], idle: true);
			await directory.Claim(root, root);
			await directory.ResumeFailed(root, nothingKept: false);
		}

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			Assert.AreEqual(root, await directory.FindRoot(root));

			// Suspended for having nothing to do, as before the resume: an event resumes it, not the start of the host.
			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
		}
	}

	[TestMethod]
	public async Task TreeInMemoryWhenTheProcessEnded_IsUnfinishedUntilTheNextHostClaimsIt()
	{
		var root = SessionId.FromString("root");

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			await directory.Claim(root, root);
		}

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			Assert.AreSequenceEqual([root], await directory.ReadUnfinishedTrees().ReadAll());

			await directory.Claim(root, root);

			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
		}
	}

	[TestMethod]
	public async Task TreeThatThisHostStarted_IsNotUnfinished()
	{
		var root = SessionId.FromString("root");

		await using var storage = await Open();
		using var directory = await Create(storage);

		await directory.Claim(root, root);

		Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
	}

	[TestMethod]
	public async Task Claim_TellsWhetherTheTreeWasKnown()
	{
		var root = SessionId.FromString("root");

		await using var storage = await Open();
		using var directory = await Create(storage);

		Assert.IsFalse(await directory.Claim(root, root));
		Assert.IsTrue(await directory.Claim(root, SessionId.FromString("child")));

		await directory.TreeSuspended(root, [root], idle: true);
		Assert.IsTrue(await directory.Claim(root, root));

		await directory.MachineEnded(root);
		Assert.IsFalse(await directory.Claim(root, root));
	}

	[TestMethod]
	public async Task FindRoot_WhileTheStorageKeepsTheEndOfTheRoot_KnowsItAtOnce()
	{
		var root = SessionId.FromString("root");
		var child = SessionId.FromString("child");

		await using var storage = new HangingStorage(await Open());
		using var directory = await Create(storage);

		await directory.Claim(root, root);
		await directory.Claim(root, child);

		storage.Hang();
		var ended = directory.MachineEnded(root).AsTask();
		await storage.Hangs;

		var found = directory.FindRoot(child);

		Assert.IsTrue(found.IsCompleted);
		Assert.IsNull(await found);

		storage.Release();
		await ended;

		Assert.IsNull(await directory.FindRoot(child));
	}

	/// <summary>
	///     The end of a machine that the storage did not keep is written down again after a second. The clock stands still
	///     here: nothing waits for that second but the call itself, and the next record takes the kept one with it.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task StorageFailedForOneTree_AnotherTreeIsClaimedMeanwhile_AndNothingIsLost()
	{
		var ended = SessionId.FromString("ended");
		var started = SessionId.FromString("started");
		var clock = new SchedulerClock();
		var storageProvider = new CrashStorage();

		await using (var storage = new FailingStorage(await storageProvider.GetTransactionalStorage(partition: "host", section: null, key: "dir")))
		{
			using var directory = await Create(storage, clock);

			await directory.Claim(ended, ended);

			storage.Fails = true;
			var told = directory.MachineEnded(ended).AsTask();
			await Assert.ThrowsExactlyAsync<IOException>(() => directory.Claim(started, started).AsTask());
			Assert.IsNull(await directory.FindRoot(started));

			storage.Fails = false;
			await directory.Claim(started, started);
			Assert.IsFalse(told.IsCompleted);

			// What a process started now finds: the end of the first machine was written with the claim of the second one.
			await using (var kept = await (await storageProvider.Copy()).GetTransactionalStorage(partition: "host", section: null, key: "dir"))
			{
				using var next = await Create(kept);

				Assert.IsNull(await next.FindRoot(ended));
				Assert.AreEqual(started, await next.FindRoot(started));
			}

			await clock.AdvanceUntil(told, TimeSpan.FromSeconds(1));
			await told;
		}
	}

	/// <summary>The session is taken again before the storage kept the end of its first machine: the later call wins.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task SessionClaimedAgainBeforeItsEndIsWrittenDown_IsKnown_InThisHostAndAfterTheNextStart()
	{
		var root = SessionId.FromString("root");
		var clock = new SchedulerClock();

		await using (var storage = new FailingStorage(await Open()))
		{
			using var directory = await Create(storage, clock);

			await directory.Claim(root, root);

			storage.Fails = true;
			var told = directory.MachineEnded(root).AsTask();
			await storage.Failed;

			storage.Fails = false;
			await directory.Claim(root, root);
			await clock.AdvanceUntil(told, TimeSpan.FromSeconds(1));
			await told;

			Assert.AreEqual(root, await directory.FindRoot(root));
		}

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			Assert.AreEqual(root, await directory.FindRoot(root));
		}
	}

	/// <summary>
	///     Another process has written the storage of this host: it never takes a write of this one again. Whoever tells
	///     the directory something, as the suspend of the host does, must not wait for that write forever.
	/// </summary>
	[TestMethod]
	[Timeout(5000)]
	[Ignore("LocalStateMachineDirectory.WriteDown repeats a write each second also after a StorageLockedException, which no repetition cures: a suspend of the host does not end")]
	public async Task StorageBelongsToAnotherHost_TheEndOfAMachineIsNotRepeatedForever()
	{
		var root = SessionId.FromString("root");

		await using var storage = new FailingStorage(await Open());
		using var directory = await Create(storage, new SchedulerClock());

		await directory.Claim(root, root);

		storage.Failure = new StorageLockedException("Somebody else wrote.");
		storage.Fails = true;

		await Assert.ThrowsExactlyAsync<StorageLockedException>(() => directory.MachineEnded(root).AsTask());
	}

	private async Task<int> CountRecords()
	{
		await using var storage = await Open();

		return new RecordLog(storage).Read().Count();
	}

	private static async Task<LocalStateMachineDirectory> Create(ITransactionalStorage storage, TimeProvider? timeProvider = null)
	{
		var directory = new LocalStateMachineDirectory
						{
							Storage = storage,
							TimeProvider = timeProvider ?? TimeProvider.System,
							Logger = Mock.Of<ILogger<LocalStateMachineDirectory>>()
						};

		await directory.InitializeAsync();

		return directory;
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", section: null, key: "dir");

	/// <summary>A storage whose check points fail for as long as a test says.</summary>
	private sealed class FailingStorage(ITransactionalStorage inner) : ITransactionalStorage
	{
		private readonly TaskCompletionSource _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public bool Fails { get; set; }

		public Exception Failure { get; set; } = new IOException("The storage fails.");

		/// <summary>Completes when the first check point failed.</summary>
		public Task Failed => _failed.Task;

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => inner.DisposeAsync();

	#endregion

	#region Interface IDisposable

		public void Dispose() => inner.Dispose();

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => inner.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => inner.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => inner.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => inner.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public ValueTask CheckPoint(int level)
		{
			if (Fails)
			{
				_failed.TrySetResult();

				throw Failure;
			}

			return inner.CheckPoint(level);
		}

		public ValueTask Shrink() => inner.Shrink();

	#endregion
	}
}
