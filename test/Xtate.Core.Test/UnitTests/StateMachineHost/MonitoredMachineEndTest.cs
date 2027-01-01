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
using Xtate.Class;
using Xtate.Core.Test.DevTests;
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Internal;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class MonitoredMachineEndTest
{
	private const string Waiting = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								     <state id="waiting">
								       <onentry><log label="waiting"/></onentry>
								       <transition event="go" target="done"/>
								     </state>
								     <final id="done"/>
								   </scxml>
								   """;

	private const string WithBusyChild = """
										 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null">
										   <state id="parent">
										     <invoke type="scxml">
										       <content>
										         <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null">
										           <state id="child"><onentry><log label="busy"/></onentry></state>
										         </scxml>
										       </content>
										     </invoke>
										   </state>
										 </scxml>
										 """;

	[TestMethod]
	public async Task RequestedDestroyIsNotLoggedAsAnError()
	{
		var fixture = new Fixture();
		await using var container = fixture.CreateContainer();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var sessionId = SessionId.FromString("destroyed-session");

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = sessionId }, SecurityContext.Standard);
		await fixture.Labels.WaitFor(label: "waiting", count: 1);

		await scopeManager.Destroy(sessionId);
		await Assert.ThrowsAsync<StateMachineDestroyedException>(async () => await result.GetResult());

		await fixture.AssertNoErrorIsLogged();
		fixture.AssertOutcome("destroyed");
	}

	[TestMethod]
	public async Task OrdinarySuspendIsNotLoggedAsAnError()
	{
		var fixture = new Fixture();
		await using var container = fixture.CreateContainer();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = SessionId.FromString("suspended-session") }, SecurityContext.Standard);
		await fixture.Labels.WaitFor(label: "waiting", count: 1);

		var persistedHost = await container.GetRequiredService<IPersistedStateMachineHost>();
		await persistedHost.Suspend();
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());

		await fixture.AssertNoErrorIsLogged();
		fixture.AssertOutcome("suspended");
	}

	/// <summary>
	///     The child suspends itself after its parent did and gave up the invoke. Nobody waits for the result of the invoke
	///     then, but its end is no failure.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task SuspendOfAChildAfterItsParentIsNotLoggedAsAnError()
	{
		var fixture = new Fixture();
		await using var container = fixture.CreateContainer();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var persistedHost = await container.GetRequiredService<IPersistedStateMachineHost>();

		// The child stays in the middle of its macrostep while the host is suspended.
		fixture.Labels.Hold("busy");
		var parent = await scopeManager.Start(new ScxmlStringStateMachine(WithBusyChild) { SessionId = SessionId.FromString("suspended-before-its-child") }, SecurityContext.Standard);
		await fixture.Labels.WaitFor(label: "busy", count: 1);

		var suspend = persistedHost.Suspend().AsTask();

		try
		{
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await parent.GetResult());
		}
		finally
		{
			fixture.Labels.Release();
		}

		await suspend;

		await fixture.AssertNoErrorIsLogged();
	}

	/// <summary>The same for a destroy: the child ends after its parent gave up the invoke.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task RequestedDestroyOfAMachineWithABusyChildIsNotLoggedAsAnError()
	{
		var fixture = new Fixture();
		await using var container = fixture.CreateContainer();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var sessionId = SessionId.FromString("destroyed-with-its-child");

		fixture.Labels.Hold("busy");
		var parent = await scopeManager.Start(new ScxmlStringStateMachine(WithBusyChild) { SessionId = sessionId }, SecurityContext.Standard);
		await fixture.Labels.WaitFor(label: "busy", count: 1);

		var destroy = scopeManager.Destroy(sessionId).AsTask();
		fixture.Labels.Release();
		await destroy;

		await Assert.ThrowsAsync<StateMachineDestroyedException>(async () => await parent.GetResult());

		await fixture.AssertNoErrorIsLogged();
	}

	private sealed class Fixture
	{
		private const int EndedEventId = 14902;

		private readonly LogRecorder<StateMachineScopeManager> _log = new();

		private readonly ConcurrentQueue<Task> _observed = new();

		public Labels Labels { get; } = new();

		public Container CreateContainer() =>
			Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																			 {
																				 services.AddConstant<IStorageProvider>(new StateMachinePersistenceTest.TestStorage());
																				 services.AddConstant(
																					 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																				 services.AddConstant<ILogController>(Labels);
																				 services.AddConstant<ILogger<StateMachineScopeManager>>(_log);
																				 services.AddConstant<ITaskMonitor>(new ObservingTaskMonitor(_observed));
																			 });

		/// <summary>The record of the end is written before the result is given.</summary>
		public void AssertOutcome(string outcome) => Assert.Contains($"Outcome: [{outcome}]", _log.Records.Single(static record => record.EventId == EndedEventId).Message!);

		/// <summary>Gives every task the host handed over to the real task monitor and checks what that writes.</summary>
		public async Task AssertNoErrorIsLogged()
		{
			Assert.IsNotEmpty(_observed, message: "The controller did not hand its execution to the task monitor.");

			var logger = new Mock<ILogger<TaskMonitor.Services.TaskMonitor>>();
			var monitor = new TaskMonitor.Services.TaskMonitor { Logger = logger.Object };

			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

			foreach (var task in _observed)
			{
				// The monitor gets a task that has not ended yet, as in the host. Its continuation runs inside SetException, so the record is written when that returns.
				var pending = new TaskCompletionSource<bool>();
				monitor.Forget(pending.Task);

				try
				{
					await task.WaitAsync(timeout.Token);
					pending.SetResult(true);
				}
				catch (Exception ex) when (task.IsCompleted)
				{
					pending.SetException(ex);
				}
			}

			logger.Verify(
				static value => value.Write<Exception>(Level.Error, 10002, It.IsAny<LoggingInterpolatedStringHandler>(), It.IsAny<Exception>()), Times.Never,
				failMessage: "An ordinary end of the machine is logged as a failed task.");
		}
	}

	private sealed class ObservingTaskMonitor(ConcurrentQueue<Task> observed) : ITaskMonitor
	{
	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) => observed.Enqueue(task);

		public void Forget(ValueTask valueTask, string? operation) => observed.Enqueue(valueTask.AsTask());

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) => observed.Enqueue(valueTask.AsTask());

	#endregion
	}
}
