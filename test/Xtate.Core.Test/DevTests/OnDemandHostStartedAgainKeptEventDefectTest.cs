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

using System.IO;
using System.Threading;
using Xtate.Class;
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A host that is stopped and started again in the same process, over the same
///     <see cref="LocalSuspendedEventScheduler" />. A kept event the host read once and did not complete is to be given to
///     the host that starts next (<see cref="ISuspendedEventScheduler.ReadDueEvents" />).
/// </summary>
[TestClass]
public class OnDemandHostStartedAgainKeptEventDefectTest
{
	private const int SendFailedEventId = 15652;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="wait">
								     <state id="wait">
								       <onentry>
								         <log label="entered" />
								         <send id="late-send" event="late" delay="3600s" />
								       </onentry>
								       <transition event="late"><log label="late" /></transition>
								     </state>
								   </scxml>
								   """;

	private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

	/// <summary>
	///     The time of the event comes, and its machine cannot be resumed once: the host records that the event is kept
	///     until the next start of a host. The host is stopped and started again in the same process.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[Timeout(60000)]
	public async Task KeptEventThatCouldNotBeSent_IsSentWhenTheHostIsStartedAgainInTheSameProcess()
	{
		var sessionId = SessionId.FromString(@"started-again-kept-event");
		var storage = new OpenFailingStorage(new StateMachinePersistenceTest.TestStorage());
		var labels = new Labels();
		var clock = new SchedulerClock();
		var hostRecords = new LogRecorder<OnDemandStateMachineHost>();

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(storage);
																												 services.AddConstant(
																													 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel ==
																														 PersistenceLevel.StableState));
																												 services.AddConstant(
																													 Mock.Of<ISuspendOnIdleTimeout>(options => options.IdleTimeout == IdleTimeout));
																												 services.AddConstant<ILogController>(labels);
																												 services.AddConstant<TimeProvider>(clock);
																												 services.AddConstant<ILogger<OnDemandStateMachineHost>>(hostRecords);
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var stay = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		var tree = (await container.GetRequiredService<StateMachineTreeCollection>()).Find(sessionId);

		Assert.IsNotNull(tree);

		var result = stay.GetResult().AsTask();

		await clock.AdvanceUntil(result, IdleTimeout);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result);
		await tree.Ended;

		var openFailed = storage.FailNextOpen(@"sm-" + sessionId);
		clock.Advance(TimeSpan.FromHours(1));
		await clock.AdvanceUntil(openFailed, TimeSpan.FromSeconds(1));
		await hostRecords.WaitFor(SendFailedEventId);

		await host.Stop();
		await host.Start();

		// The storage works again, and the scheduler keeps the event: the host that started sends it.
		var sent = labels.WaitFor(label: @"late", count: 1);

		await clock.AdvanceUntil(sent, TimeSpan.FromSeconds(1));
		await sent;

		Assert.AreEqual(expected: 1, labels.Count(@"entered"));

		await host.Suspend();
	}

	/// <summary>A storage whose next open in a partition fails once when a test asks for it, like a transient I/O error.</summary>
	private sealed class OpenFailingStorage(IStorageProvider inner) : IStorageProvider
	{
		private TaskCompletionSource? _openFails;

		private string? _openFailsIn;

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			if (partition == _openFailsIn && section is null && Interlocked.Exchange(ref _openFails, value: null) is { } openFails)
			{
				openFails.SetResult();

				throw new IOException(@"Transient storage failure.");
			}

			return inner.GetTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

	#endregion

		/// <summary>The next storage of the root opened in the partition is not opened. The task completes when that happened.</summary>
		public Task FailNextOpen(string partition)
		{
			var openFails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			_openFailsIn = partition;
			Volatile.Write(ref _openFails, openFails);

			return openFails.Task;
		}
	}
}
