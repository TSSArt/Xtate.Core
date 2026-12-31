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
using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     What the directory of a host that suspends its trees on demand (<see cref="LocalStateMachineDirectory" />) knows
///     after the host suspended a tree, ended a machine or failed to resume a tree: which machines it finds by their root,
///     and which trees the next host resumes at its start.
/// </summary>
[TestClass]
public class OnDemandDirectoryKnowsTreeTest
{
	private const string ParentWithChild = """
										   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
										     <state id="p">
										       <invoke id="c" type="scxml">
										         <content>
										           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
										             <state id="s">
										               <onentry><log label="child" /></onentry>
										               <transition event="end" target="f" />
										             </state>
										             <final id="f" />
										           </scxml>
										         </content>
										       </invoke>
										       <transition event="end"><send event="end" target="#_c" /></transition>
										       <transition event="done.invoke.c"><log label="childDone" /></transition>
										       <transition event="ping"><log label="ping" /></transition>
										       <transition event="finish" target="done" />
										     </state>
										     <final id="done" />
										   </scxml>
										   """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task IdleTree_RootAndInvokedMachineAreFoundByTheRoot_AndTheNextHostsDoNotResumeItAtStart()
	{
		var sessionId = SessionId.FromString(@"directory-idle-tree");
		var run = new Run();
		SessionId childSessionId;

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run, sessionId);

			childSessionId = run.Claims.InvokedIn(sessionId).Single();

			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));
			Assert.AreEqual(sessionId, await directory.FindRoot(childSessionId));
		}

		// The second start reads what the first one wrote down in place of every record.
		for (var start = 1; start <= 2; start++)
		{
			await using var container = run.CreateContainer();
			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));
			Assert.AreEqual(sessionId, await directory.FindRoot(childSessionId));
		}

		// An event for the invoked machine resumes the tree by its root.
		await using (var container = run.CreateContainer())
		{
			await StartHost(container);
			await Send(container, childSessionId, name: @"end");
			await run.Labels.WaitFor(label: @"childDone", count: 1);

			Assert.AreEqual(expected: 1, run.Labels.Count(@"child"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task TreeSuspendedWithTheHostBeforeItsIdleTimeIsUp_IsFoundAndIsResumedByTheNextHostAtStart()
	{
		var sessionId = SessionId.FromString(@"directory-host-suspended-tree");
		var run = new Run();
		SessionId childSessionId;

		await using (var container = run.CreateContainer())
		{
			var scopeManager = await StartHost(container);
			var stay = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithChild) { SessionId = sessionId }, SecurityContext.Standard);
			await run.Labels.WaitFor(label: @"child", count: 1);

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => stay.GetResult().AsTask());

			childSessionId = run.Claims.InvokedIn(sessionId).Single();
		}

		await using (var container = run.CreateContainer())
		{
			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.AreSequenceEqual([sessionId], await directory.ReadUnfinishedTrees().ReadAll());
			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));
			Assert.AreEqual(sessionId, await directory.FindRoot(childSessionId));

			// The host resumes it without an event: the tree is in memory when it takes the next one.
			await StartHost(container);
			await run.Claims.WaitForClaims(sessionId, count: 2);

			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task InvokedMachineThatEndedBeforeTheTreeWasSuspended_IsNotKnownAndItsRootIs()
	{
		var sessionId = SessionId.FromString(@"directory-invoked-ended");
		var run = new Run();
		SessionId childSessionId;

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run, sessionId);

			childSessionId = run.Claims.InvokedIn(sessionId).Single();

			// The tree is resumed, and the invoked machine ends.
			await Send(container, sessionId, name: @"end");
			await run.Labels.WaitFor(label: @"childDone", count: 1);
			await LetSuspend(container, run, sessionId);

			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsNull(await directory.FindRoot(childSessionId));
			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));
		}

		await using (var container = run.CreateContainer())
		{
			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsNull(await directory.FindRoot(childSessionId));
			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));
			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
		}
	}

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task RootThatEndedAfterItsTreeWasResumed_NoMachineOfTheTreeIsKnownAnyMore()
	{
		var sessionId = SessionId.FromString(@"directory-root-ended");
		var run = new Run();
		SessionId childSessionId;

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run, sessionId);

			childSessionId = run.Claims.InvokedIn(sessionId).Single();

			// An event resumes the tree, and the root ends: the machine it invoked ends with it.
			await Send(container, sessionId, name: @"ping");
			await run.Labels.WaitFor(label: @"ping", count: 1);

			var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

			Assert.IsNotNull(tree);

			await Send(container, sessionId, name: @"finish");
			await tree.Ended;

			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsNull(await directory.FindRoot(sessionId));
			Assert.IsNull(await directory.FindRoot(childSessionId));
		}

		await using (var container = run.CreateContainer())
		{
			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsNull(await directory.FindRoot(sessionId));
			Assert.IsNull(await directory.FindRoot(childSessionId));
			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
		}
	}

	/// <summary>
	///     The resume fails after the root was claimed: the tree is suspended as it was before, for having nothing to do. The
	///     next host does not resume it at its start, and an event resumes it.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	public async Task IdleTreeWhoseResumeFailedAfterItWasClaimed_IsStillIdleForTheNextHost()
	{
		var sessionId = SessionId.FromString(@"directory-resume-failed");
		var run = new Run();

		await using (var container = run.CreateContainer())
		{
			await StartAndLetSuspend(container, run, sessionId);

			// What the machine keeps cannot be read once it is let into the host.
			run.Storage.FailRead = (partition, key) => partition == @"sm-" + sessionId && key == @"smd";

			await Assert.ThrowsAsync<Exception>(() => Send(container, sessionId, name: @"ping"));
			await run.Claims.WaitForResumeFailed(sessionId);

			run.Storage.FailRead = null;

			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));
			Assert.AreEqual(expected: 2, run.Claims.ClaimsOf(sessionId));
		}

		await using (var container = run.CreateContainer())
		{
			var directory = await container.GetRequiredService<IStateMachineDirectory>();

			Assert.IsEmpty(await directory.ReadUnfinishedTrees().ReadAll());
			Assert.AreEqual(sessionId, await directory.FindRoot(sessionId));

			await StartHost(container);
			await Send(container, sessionId, name: @"ping");
			await run.Labels.WaitFor(label: @"ping", count: 1);

			Assert.AreEqual(expected: 1, run.Labels.Count(@"child"));

			await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();
		}
	}

	/// <summary>Lets the idle time of a tree in memory pass: it is suspended.</summary>
	private static async Task LetSuspend(Container container, Run run, SessionId sessionId)
	{
		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		await run.Clock.AdvanceUntil(tree.Ended, IdleTimeout);
	}

	/// <summary>Starts the host and the machine, and lets the idle time of the tree pass: it is suspended.</summary>
	private static async Task StartAndLetSuspend(Container container, Run run, SessionId sessionId)
	{
		var scopeManager = await StartHost(container);
		var stay = await scopeManager.Start(new ScxmlStringStateMachine(ParentWithChild) { SessionId = sessionId }, SecurityContext.Standard);
		await run.Labels.WaitFor(label: @"child", count: 1);

		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		var result = stay.GetResult().AsTask();

		await run.Clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);
		await tree.Ended;
	}

	private static async Task Send(Container container, SessionId sessionId, string name)
	{
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();

		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
	}

	private static async Task<IStateMachineScopeManager> StartHost(Container container)
	{
		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		return await container.GetRequiredService<IStateMachineScopeManager>();
	}

	/// <summary>What the hosts of one test share, one after another: the storage, the clock and what is observed.</summary>
	private sealed class Run
	{
		public SchedulerClock Clock { get; } = new();

		public Labels Labels { get; } = new();

		public ReadFailingStorage Storage { get; } = new(new StateMachinePersistenceTest.TestStorage());

		/// <summary>The claims the directories of all hosts of the test were given.</summary>
		public ClaimRecorder Claims { get; } = new();

		public Container CreateContainer() =>
			Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																					 {
																						 services.AddConstant<IStorageProvider>(Storage);
																						 services.AddConstant(
																							 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																						 services.AddConstant(Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
																						 services.AddConstant<ILogController>(Labels);
																						 services.AddConstant<TimeProvider>(Clock);
																						 services.AddSharedDecorator<IStateMachineDirectory>(
																							 SharedWithin.Container, (_, directory) => new ObservedDirectory(directory, Claims));
																					 });
	}

	/// <summary>
	///     Which machines were claimed in which tree, and which resumes failed: the test learns the session of an invoked
	///     machine here.
	/// </summary>
	private sealed class ClaimRecorder
	{
		private readonly Signal _changed = new();

		private readonly List<(SessionId RootSessionId, SessionId SessionId)> _claims = [];

		private readonly List<SessionId> _resumeFailed = [];

		public void Claimed(SessionId rootSessionId, SessionId sessionId)
		{
			lock (_claims)
			{
				_claims.Add((rootSessionId, sessionId));
			}

			_changed.Raise();
		}

		public void ResumeFailed(SessionId rootSessionId)
		{
			lock (_claims)
			{
				_resumeFailed.Add(rootSessionId);
			}

			_changed.Raise();
		}

		/// <summary>The sessions of the machines that were claimed in the tree of the root and are not the root.</summary>
		public IReadOnlyList<SessionId> InvokedIn(SessionId rootSessionId)
		{
			lock (_claims)
			{
				return [.. _claims.Where(claim => claim.RootSessionId == rootSessionId && claim.SessionId != rootSessionId).Select(static claim => claim.SessionId).Distinct()];
			}
		}

		/// <summary>The times the machine of the session was claimed.</summary>
		public int ClaimsOf(SessionId sessionId)
		{
			lock (_claims)
			{
				return _claims.Count(claim => claim.SessionId == sessionId);
			}
		}

		public Task WaitForClaims(SessionId sessionId, int count) => _changed.WaitFor(() => ClaimsOf(sessionId) >= count, () => $"claim #{count} of {sessionId.Value}");

		public Task WaitForResumeFailed(SessionId rootSessionId)
		{
			return _changed.WaitFor(Failed, () => $"the failed resume of {rootSessionId.Value}");

			bool Failed()
			{
				lock (_claims)
				{
					return _resumeFailed.Contains(rootSessionId);
				}
			}
		}
	}

	/// <summary>Stands before the directory of the host and tells the recorder what the directory was told, after it knows.</summary>
	private sealed class ObservedDirectory(IStateMachineDirectory directory, ClaimRecorder claims) : IStateMachineDirectory
	{
	#region Interface IStateMachineDirectory

		public IAsyncEnumerable<SessionId> ReadLostTrees() => directory.ReadLostTrees();

		public IAsyncEnumerable<SessionId> ReadUnfinishedTrees() => directory.ReadUnfinishedTrees();

		public async ValueTask<bool> Claim(SessionId rootSessionId, SessionId sessionId)
		{
			var isKnown = await directory.Claim(rootSessionId, sessionId);

			claims.Claimed(rootSessionId, sessionId);

			return isKnown;
		}

		public ValueTask<SessionId?> FindRoot(SessionId sessionId) => directory.FindRoot(sessionId);

		public ValueTask MachineEnded(SessionId sessionId) => directory.MachineEnded(sessionId);

		public async ValueTask ResumeFailed(SessionId rootSessionId, bool nothingKept)
		{
			await directory.ResumeFailed(rootSessionId, nothingKept);

			claims.ResumeFailed(rootSessionId);
		}

		public ValueTask TreeSuspended(SessionId rootSessionId, IReadOnlyList<SessionId> sessionIds, bool idle) => directory.TreeSuspended(rootSessionId, sessionIds, idle);

	#endregion
	}

	/// <summary>The storage cannot be read where a test says, like a damaged or unreachable disk.</summary>
	private sealed class ReadFailingStorage(IStorageProvider inner) : IStorageProvider
	{
		/// <summary>The partition and the key of a storage of a root.</summary>
		public Func<string?, string, bool>? FailRead { get; set; }

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key) =>
			section is null && FailRead?.Invoke(partition, key) == true ? throw new IOException(@"The storage cannot be read.") : inner.GetTransactionalStorage(partition, section, key);

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion
	}
}
