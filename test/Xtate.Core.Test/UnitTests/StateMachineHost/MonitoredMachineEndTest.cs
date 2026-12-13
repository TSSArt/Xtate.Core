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

using System.Collections.Concurrent;
using System.Threading;
using Xtate.Core.Test.DevTests;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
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

	[TestMethod]
	[Ignore("StateMachineRuntimeController.ExecuteAsync: rethrows the StateMachineDestroyedException of a requested destroy to the TaskMonitor, which writes an Error record 'task failed' for an ordinary destroy.")]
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
	}

	[TestMethod]
	[Ignore("StateMachineRuntimeController.ExecuteAsync: rethrows the StateMachineSuspendedException of an ordinary suspend of a persisted machine to the TaskMonitor, which writes an Error record 'task failed'.")]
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
	}

	private sealed class Fixture
	{
		private readonly ConcurrentQueue<Task> _observed = new();

		public Labels Labels { get; } = new();

		public Container CreateContainer() =>
			Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																			 {
																				 services.AddConstant<IStorageProvider>(new StateMachinePersistenceTest.TestStorage());
																				 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																				 services.AddConstant<ILogController>(Labels);
																				 services.AddConstant<ITaskMonitor>(new ObservingTaskMonitor(_observed));
																			 });

		/// <summary>Gives every task the host handed over to the real task monitor and checks what that writes.</summary>
		public async Task AssertNoErrorIsLogged()
		{
			Assert.IsNotEmpty(_observed, "The controller did not hand its execution to the task monitor.");

			var logger = new Mock<ILogger<Xtate.TaskMonitor.Services.TaskMonitor>>();
			var monitor = new Xtate.TaskMonitor.Services.TaskMonitor { Logger = logger.Object };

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

			logger.Verify(static value => value.Write<Exception>(Level.Error, 10002, It.IsAny<LoggingInterpolatedStringHandler>(), It.IsAny<Exception>()), Times.Never, "An ordinary end of the machine is logged as a failed task.");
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
