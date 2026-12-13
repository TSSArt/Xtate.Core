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

using Xtate.Core.Test.DevTests;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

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
	public async Task IdleTreeWhoseResumeFailed_IsNotResumedWhenTheHostStartsAgain()
	{
		var root = SessionId.FromString("root");

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			await directory.Claim(root, root);
			await directory.TreeSuspended(root, [root], idle: true);
			await directory.Claim(root, root);
			await directory.ResumeFailed(root);
		}

		var resumes = 0;

		await using (var storage = await Open())
		{
			using var directory = await Create(storage, () => resumes++);

			Assert.AreEqual(root, await directory.FindRoot(root));
		}

		// Suspended for having nothing to do, as before the resume: an event resumes it, not the start of the host.
		Assert.AreEqual(expected: 0, resumes);
	}

	[TestMethod]
	public async Task TreeInMemoryWhenTheProcessEnded_IsResumedWhenTheHostStartsAgain()
	{
		var root = SessionId.FromString("root");

		await using (var storage = await Open())
		{
			using var directory = await Create(storage);

			await directory.Claim(root, root);
		}

		var resumes = 0;

		await using (var storage = await Open())
		{
			using var directory = await Create(storage, () => resumes++);
		}

		Assert.AreEqual(expected: 1, resumes);
	}

	[TestMethod]
	public async Task FindRoot_WhileTheStorageKeepsARecord_AnswersFromWhatIsKeptAlready()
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
		Assert.AreEqual(root, await found);

		storage.Release();
		await ended;

		Assert.IsNull(await directory.FindRoot(child));
	}

	private async Task<int> CountRecords()
	{
		await using var storage = await Open();

		return new RecordLog(storage).Read().Count();
	}

	/// <param name="storage">The storage of the directory.</param>
	/// <param name="resuming">Called when the directory resumes the trees that did not finish; without it, none may be.</param>
	private static async Task<LocalStateMachineDirectory> Create(ITransactionalStorage storage, Action? resuming = null)
	{
		var directory = new LocalStateMachineDirectory
						{
							Storage = storage,
							ScopeManager = () =>
										   {
											   if (resuming is null)
											   {
												   throw new AssertFailedException("No tree is resumed when the host starts.");
											   }

											   resuming();

											   return new ValueTask<IOnDemandStateMachineScopeManager>(Mock.Of<IOnDemandStateMachineScopeManager>());
										   },
							TimeProvider = TimeProvider.System,
							TaskMonitor = Mock.Of<ITaskMonitor>(),
							Logger = Mock.Of<ILogger<LocalStateMachineDirectory>>()
						};

		await directory.InitializeAsync();

		return directory;
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", key: "dir");

	/// <summary>A storage whose next check point does not end until it is released.</summary>
	private sealed class HangingStorage(ITransactionalStorage inner) : ITransactionalStorage
	{
		private readonly TaskCompletionSource _hangs = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private bool _hang;

		public Task Hangs => _hangs.Task;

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

		public async ValueTask CheckPoint(int level)
		{
			if (_hang)
			{
				_hang = false;
				_hangs.SetResult();

				await _released.Task;
			}

			await inner.CheckPoint(level);
		}

		public ValueTask Shrink() => inner.Shrink();

	#endregion

		public void Hang() => _hang = true;

		public void Release() => _released.SetResult();
	}
}
