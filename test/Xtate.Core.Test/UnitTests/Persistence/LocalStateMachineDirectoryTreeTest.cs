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

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     What <see cref="LocalStateMachineDirectory" /> knows of a suspended tree from the claims of its machines and from
///     how the tree was suspended, in the same host and after the host started again once and twice (the second start
///     reads what the first one wrote in place of every record).
/// </summary>
[TestClass]
public class LocalStateMachineDirectoryTreeTest
{
	private static readonly SessionId Root = SessionId.FromString("root");

	private static readonly SessionId Child = SessionId.FromString("child");

	private static readonly SessionId GrandChild = SessionId.FromString("grandchild");

	private static readonly SessionId OtherRoot = SessionId.FromString("other-root");

	private readonly StateMachinePersistenceTest.TestStorage _storageProvider = new();

	[TestMethod]
	public async Task IdleTree_EveryMachineThatWasClaimedInItIsFoundByItsRoot_InThisHostAndAfterEachStart()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.Claim(Root, Child);
					   await directory.Claim(Root, GrandChild);
					   await directory.Claim(OtherRoot, OtherRoot);
					   await Suspended(directory, Root, idle: true);

					   await AssertTreeOfRootIsKnown(directory);
				   });

		for (var start = 1; start <= 2; start++)
		{
			await Stay(async directory =>
					   {
						   await AssertTreeOfRootIsKnown(directory);

						   // An event resumes the idle tree, not the start of the host; the other tree was in memory when the host ended.
						   Assert.AreSequenceEqual([OtherRoot], await directory.ReadUnfinishedTrees().ReadAll());
					   });
		}

		return;

		static async Task AssertTreeOfRootIsKnown(LocalStateMachineDirectory directory)
		{
			Assert.AreEqual(Root, await directory.FindRoot(Root));
			Assert.AreEqual(Root, await directory.FindRoot(Child));
			Assert.AreEqual(Root, await directory.FindRoot(GrandChild));
			Assert.AreEqual(OtherRoot, await directory.FindRoot(OtherRoot));
		}
	}

	[TestMethod]
	public async Task TreeSuspendedReadyOrNot_IsUnfinishedAfterEachStartUntilItIsClaimed()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.Claim(Root, Child);
					   await Suspended(directory, Root, idle: false);

					   // This host started it: it is not among the trees a previous host left.
					   Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
				   });

		for (var start = 1; start <= 2; start++)
		{
			await Stay(async directory =>
					   {
						   Assert.AreSequenceEqual([Root], await directory.ReadUnfinishedTrees().ReadAll());
						   Assert.AreEqual(Root, await directory.FindRoot(Child));
					   });
		}

		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);

					   Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());

					   await Suspended(directory, Root, idle: true);
				   });

		await Stay(async directory => Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll()));
	}

	[TestMethod]
	public async Task IdleTreeThatWasResumedAndStayedInMemoryWhenTheProcessEnded_IsUnfinished()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await Suspended(directory, Root, idle: true);
					   await directory.Claim(Root, Root);
				   });

		await Stay(async directory => Assert.AreSequenceEqual([Root], await directory.ReadUnfinishedTrees().ReadAll()));
	}

	[TestMethod]
	public async Task UnfinishedTreeWhoseResumeFailed_IsUnfinishedAgainWhenTheHostStartsAgain()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await Suspended(directory, Root, idle: false);
				   });

		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.ResumeFailed(Root, nothingKept: false);

					   Assert.AreEqual(Root, await directory.FindRoot(Root));
				   });

		for (var start = 1; start <= 2; start++)
		{
			await Stay(async directory => Assert.AreSequenceEqual([Root], await directory.ReadUnfinishedTrees().ReadAll()));
		}
	}

	[TestMethod]
	public async Task IdleTreeWhoseResumeFailedTwice_IsStillIdleWhenTheHostStartsAgain()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.Claim(Root, Child);
					   await Suspended(directory, Root, idle: true);
					   await directory.Claim(Root, Root);
					   await directory.ResumeFailed(Root, nothingKept: false);
				   });

		// The second failure is in the next host: what the tree was before the resume is known there too.
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.ResumeFailed(Root, nothingKept: false);
				   });

		await Stay(async directory =>
				   {
					   Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
					   Assert.AreEqual(Root, await directory.FindRoot(Child));
				   });
	}

	[TestMethod]
	public async Task RootEnded_WholeTreeIsForgotten_InThisHostAndAfterTheHostStartsAgain()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.Claim(Root, Child);
					   await directory.Claim(OtherRoot, OtherRoot);
					   await Suspended(directory, OtherRoot, idle: true);
					   await directory.MachineEnded(Root);

					   Assert.IsNull(await directory.FindRoot(Root));
					   Assert.IsNull(await directory.FindRoot(Child));
					   Assert.AreEqual(OtherRoot, await directory.FindRoot(OtherRoot));
				   });

		await Stay(async directory =>
				   {
					   Assert.IsNull(await directory.FindRoot(Root));
					   Assert.IsNull(await directory.FindRoot(Child));
					   Assert.AreEqual(OtherRoot, await directory.FindRoot(OtherRoot));
					   Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
				   });

		// The other root and its tree, which is suspended for having nothing to do.
		Assert.AreEqual(expected: 2, await CountRecords());
	}

	[TestMethod]
	public async Task RootOfASuspendedTreeEndedInTheNextHost_WholeTreeIsForgotten()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.Claim(Root, Child);
					   await Suspended(directory, Root, idle: false);
				   });

		// The next host found nothing kept of the root: it tells that the root ended without having claimed it.
		await Stay(async directory =>
				   {
					   await directory.MachineEnded(Root);

					   Assert.IsNull(await directory.FindRoot(Child));
					   Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
				   });

		await Stay(async directory =>
				   {
					   Assert.IsNull(await directory.FindRoot(Root));
					   Assert.IsNull(await directory.FindRoot(Child));
					   Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
				   });

		Assert.AreEqual(expected: 0, await CountRecords());
	}

	[TestMethod]
	public async Task InvokedMachineThatEndedBeforeTheTreeWasSuspended_IsNotKnownAndTheOthersAre()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await directory.Claim(Root, Child);
					   await directory.Claim(Root, GrandChild);
					   await directory.MachineEnded(Child);
					   await Suspended(directory, Root, idle: true);

					   Assert.IsNull(await directory.FindRoot(Child));
					   Assert.AreEqual(Root, await directory.FindRoot(GrandChild));
				   });

		for (var start = 1; start <= 2; start++)
		{
			await Stay(async directory =>
					   {
						   Assert.IsNull(await directory.FindRoot(Child));
						   Assert.AreEqual(Root, await directory.FindRoot(Root));
						   Assert.AreEqual(Root, await directory.FindRoot(GrandChild));
					   });
		}
	}

	[TestMethod]
	public async Task SessionThatWasNeverClaimed_IsNotKnown()
	{
		await Stay(async directory =>
				   {
					   await directory.Claim(Root, Root);
					   await Suspended(directory, Root, idle: true);

					   Assert.IsNull(await directory.FindRoot(Child));
				   });
	}

	/// <summary>
	///     Tells the directory that the tree left the memory. The machines of the tree are those that were claimed in it and
	///     did not end: the list the directory is given with the call says nothing more.
	/// </summary>
	private static ValueTask Suspended(LocalStateMachineDirectory directory, SessionId rootSessionId, bool idle) => directory.TreeSuspended(rootSessionId, [rootSessionId], idle);

	/// <summary>One host over the storage: the directory is made, used and disposed.</summary>
	private async Task Stay(Func<LocalStateMachineDirectory, Task> action)
	{
		await using var storage = await Open();

		using var directory = new LocalStateMachineDirectory
							  {
								  Storage = storage,
								  TimeProvider = TimeProvider.System,
								  Logger = Mock.Of<ILogger<LocalStateMachineDirectory>>()
							  };

		await directory.InitializeAsync();

		await action(directory);
	}

	private async Task<int> CountRecords()
	{
		await using var storage = await Open();

		return new RecordLog(storage).Read().Count();
	}

	private ValueTask<ITransactionalStorage> Open() => _storageProvider.GetTransactionalStorage(partition: "host", section: null, key: "dir");
}
