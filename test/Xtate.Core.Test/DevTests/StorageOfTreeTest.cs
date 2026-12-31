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
using Moq;
using Xtate.Class;
using Xtate.Core.Test.UnitTests;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A tree of state machines has one partition: the invoked ones of any depth have sections in it, and it is removed
///     as a whole after the last of them left the memory.
/// </summary>
[TestClass]
public class StorageOfTreeTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <invoke id="child" type="scxml">
								         <content>
								           <scxml version="1.0" datamodel="null" initial="c">
								             <state id="c">
								               <invoke id="grandchild" type="scxml">
								                 <content>
								                   <scxml version="1.0" datamodel="null" initial="g">
								                     <state id="g"><onentry><log label="grandchild-entered" /></onentry></state>
								                   </scxml>
								                 </content>
								               </invoke>
								             </state>
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="go" target="f" />
								     </state>
								     <final id="f" />
								   </scxml>
								   """;

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(60000)]
	public async Task InvokedMachines_HaveSectionsInThePartitionOfTheRoot(bool onDemand)
	{
		var inner = new StateMachinePersistenceTest.TestStorage();

		await RunTree(
			new TreeStorage(inner), onDemand, () =>
											  {
												  CollectionAssert.AreEqual(new[] { "sm-tree" }, MachinePartitions(inner));
												  Assert.HasCount(expected: 2, inner.Sections("sm-tree"));
											  });

		Assert.IsEmpty(MachinePartitions(inner));
	}

	/// <summary>What an invoked machine left, since its own removal failed, goes with the partition of its root.</summary>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(60000)]
	public async Task StorageOfInvokedMachineIsNotRemoved_ItGoesWithItsRoot(bool onDemand)
	{
		var inner = new StateMachinePersistenceTest.TestStorage();
		var storage = new TreeStorage(inner) { FailsForSections = true };

		await RunTree(storage, onDemand, static () => { });

		Assert.AreEqual(expected: 2, storage.SectionRemovals, message: "No removal failed: the test proves nothing.");
		Assert.IsEmpty(MachinePartitions(inner));
	}

	/// <summary>Otherwise what an invoked machine still writes or has open would stay, or keep the removal from its work.</summary>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(60000)]
	public async Task PartitionOfTheRoot_IsRemovedAfterTheCleanupOfTheInvokedMachines(bool onDemand)
	{
		var storage = new TreeStorage(new StateMachinePersistenceTest.TestStorage());

		await RunTree(storage, onDemand, static () => { });

		Assert.AreEqual(expected: 2, storage.SectionRemovals);
		Assert.IsFalse(storage.RootRemovedTooEarly);
	}

	/// <summary>
	///     A root that keeps nothing does not hold its session by what is kept: only by being in memory. A new one let in now
	///     would lose its partition, and its invoked machines, to the end of the old one.
	/// </summary>
	[TestMethod]
	[Timeout(60000)]
	public async Task NewRootWithTheSession_IsRefusedWhileTheInvokedMachinesOfTheOldOneAreCleanedUp()
	{
		Exception? refusal = null;
		var storage = new TreeStorage(new StateMachinePersistenceTest.TestStorage());

		await RunTree(
			storage, onDemand: false, static () => { }, PersistenceLevel.None, async start =>
																			 {
																				 try
																				 {
																					 await start();
																				 }
																				 catch (InvalidOperationException ex)
																				 {
																					 refusal = ex;
																				 }
																			 });

		Assert.IsNotNull(refusal);
	}

	private static string[] MachinePartitions(StateMachinePersistenceTest.TestStorage storage) => [.. storage.Partitions.Where(static partition => partition.StartsWith("sm-", StringComparison.Ordinal))];

	private static async Task RunTree(TreeStorage storage,
									  bool onDemand,
									  Action whileItRuns,
									  PersistenceLevel level = PersistenceLevel.StableState,
									  Func<Func<Task>, Task>? inCleanupOfInvoked = null)
	{
		var labels = new Labels();
		var sessionId = SessionId.FromString("tree");
		var log = new RecordingLog
				  {
					  OnWrite = entry =>
								{
									if (entry.EventId == 14902 && entry.Parameters.Any(static parameter => parameter.Name == "sessionId" && parameter.Value?.ToString() == "tree"))
									{
										storage.RootEnded();
									}

									return default;
								}
				  };

		await using var container = onDemand
			? Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(AddServices)
			: Container.Create<StateMachineProcessorModule, PersistenceModule>(AddServices);

		var host = await container.GetRequiredService<IStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		storage.InSectionRemoval = () => inCleanupOfInvoked?.Invoke(async () => await Start()) ?? Task.CompletedTask;
		var result = await Start();

		await labels.WaitFor(label: "grandchild-entered", count: 1);

		whileItRuns();

		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("go")) { Type = EventType.External }, CancellationToken.None);
		await result.GetResult();
		await host.Stop();

		return;

		ValueTask<StateMachineResult> Start() => scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		void AddServices(IServiceCollection services)
		{
			services.AddConstant<IStorageProvider>(storage);
			services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == level));
			services.AddConstant<ILogController>(labels);
			services.AddConstant<ILogProvider>(log);
		}
	}

	private sealed class TreeStorage(IStorageProvider inner) : IStorageProvider
	{
		private readonly TaskCompletionSource _rootEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private volatile bool _partitionRemoved;

		private int _sectionsInRemoval;

		private int _sectionRemovals;

		public bool FailsForSections { get; init; }

		/// <summary>Runs once, when the root has ended and what an invoked machine keeps is about to be removed.</summary>
		public Func<Task>? InSectionRemoval { private get; set; }

		public int SectionRemovals => Volatile.Read(ref _sectionRemovals);

		/// <summary>The partition was removed while a section of it was still being removed.</summary>
		public bool RootRemovedTooEarly { get; private set; }

		/// <summary>The root ended, and its cleanup begins.</summary>
		public void RootEnded() => _rootEnded.TrySetResult();

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key) => inner.GetTransactionalStorage(partition, section, key);

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public async ValueTask RemoveAllTransactionalStorage(string? partition, string? section)
		{
			if (section is null)
			{
				_partitionRemoved = true;
				RootRemovedTooEarly |= Volatile.Read(ref _sectionsInRemoval) > 0;

				await inner.RemoveAllTransactionalStorage(partition, section);

				return;
			}

			Interlocked.Increment(ref _sectionsInRemoval);
			Interlocked.Increment(ref _sectionRemovals);

			// The root is at its own cleanup now. One that does not wait gets the time to remove its partition meanwhile.
			await _rootEnded.Task;

			for (var i = 0; i < 100_000 && !_partitionRemoved; i++)
			{
				await Task.Yield();
			}

			if (InSectionRemoval is { } inSectionRemoval)
			{
				InSectionRemoval = null;

				await inSectionRemoval();
			}

			Interlocked.Decrement(ref _sectionsInRemoval);

			if (FailsForSections)
			{
				throw new IOException("Transient storage failure.");
			}

			await inner.RemoveAllTransactionalStorage(partition, section);
		}

	#endregion
	}
}
