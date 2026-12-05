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

using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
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
///     An external service keeps a state while its invoke runs: a run of the invoke after a restart reads what the run
///     before it set, and an invoke that ended leaves nothing for the next invoke of the same state. The invoke has no
///     fixed
///     id: an invoke started again with the id of one that was not cleaned up yet fails
///     (InvokeRestartedWithSameIdDefectTest).
/// </summary>
[TestClass]
public class ExternalServiceStateTest
{
	private const string ServiceType = "urn:test:external-service-state";

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="working">
								     <state id="working">
								       <invoke type="urn:test:external-service-state" />
								       <transition event="leave" target="resting" />
								     </state>
								     <state id="resting">
								       <onentry><log label="resting" /></onentry>
								       <transition event="enter" target="working" />
								       <transition event="finish" target="fin" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	public async Task AnInvokeThatEndedLeavesNoStateForTheNextInvoke()
	{
		var labels = new Labels();
		var runs = new Runs();
		var sessionId = SessionId.FromString("external-service-state-memory");
		await using var container = Container.Create<StateMachineProcessorModule>(services => AddServices(services, labels, runs));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await runs.WaitFor(count: 1);

		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("leave")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: "resting", count: 1);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("enter")) { Type = EventType.External }, CancellationToken.None);
		await runs.WaitFor(count: 2);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("leave")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: "resting", count: 2);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
		await result.GetResult();

		CollectionAssert.AreEqual(new[] { Runs.None, Runs.None }, runs.Seen);
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task AnInvokeRunAgainAfterAResumeReadsTheStateItsFirstRunSet()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var runs = new Runs();
		var sessionId = SessionId.FromString("external-service-state-resumed");

		await using (var firstContainer = CreateContainer(storageProvider, labels, runs))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
			await runs.WaitFor(count: 1);
			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		await using (var secondContainer = CreateContainer(storageProvider, labels, runs))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();
			await runs.WaitFor(count: 2);
			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			// The invoke ends: the next invoke of the state starts without a state.
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("leave")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "resting", count: 1);
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("enter")) { Type = EventType.External }, CancellationToken.None);
			await runs.WaitFor(count: 3);
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("leave")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "resting", count: 2);
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "fin", count: 1);
			await host.Stop();
		}

		CollectionAssert.AreEqual(new[] { Runs.None, "run 1", Runs.None }, runs.Seen);
	}

	private static Container CreateContainer(IStorageProvider storageProvider, Labels labels, Runs runs) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 AddServices(services, labels, runs);
																		 });

	private static void AddServices(IServiceCollection services, Labels labels, Runs runs)
	{
		services.AddConstant<ILogController>(labels);
		services.AddConstant(runs);
		services.AddType<WorkService>();
		services.AddImplementation<WorkService.Provider>().For<IExternalServiceProvider>();
	}

	/// <summary>What each run of the service found in its state, in order.</summary>
	private sealed class Runs
	{
		public const string None = "(none)";

		private readonly Signal _changed = new();

		private readonly List<string> _seen = [];

		public string[] Seen
		{
			get
			{
				lock (_seen)
				{
					return [.. _seen];
				}
			}
		}

		/// <summary>Records the run and returns its number, from 1.</summary>
		public int Add(DataModelValue state)
		{
			int number;

			lock (_seen)
			{
				_seen.Add(state["step"] is { Type: DataModelValueType.String } step ? step.AsString() : None);
				number = _seen.Count;
			}

			_changed.Raise();

			return number;
		}

		public Task WaitFor(int count) => _changed.WaitFor(() => Seen.Length >= count, () => $"run #{count}. Runs: {string.Join(separator: ", ", Seen)}");
	}

	/// <summary>Records its state, sets <c>step</c> to its own run and works until it is cancelled.</summary>
	[InstantiatedByIoC]
	private sealed class WorkService : ExternalServiceBase, IResumableExternalService
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<WorkService>(ServiceType);

		public required IExternalServiceState ExternalServiceState { private get; [SetByIoC] init; }

		public required Runs Runs { private get; [SetByIoC] init; }

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState() => default;

	#endregion

		protected override async ValueTask<DataModelValue> Execute()
		{
			var number = Runs.Add(ExternalServiceState.State);

			await ExternalServiceState.SetStateProperty(property: "step", "run " + number);

			await Task.Delay(Timeout.Infinite, DestroyToken);

			return default;
		}
	}
}
