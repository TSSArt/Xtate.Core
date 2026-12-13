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
using Xtate.DataModel.Services;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

[TestClass]
public class ScopeManagerCleanupFailureTest
{
	[TestMethod]
	[Ignore("StateMachineScopeManager.Run: when the cleanup after a failed start throws, the starter gets the exception of the cleanup, and the failure of the start is lost")]
	public async Task StateMachineStart_FailsAndCleanupFails_StarterGetsTheFailureOfTheStart()
	{
		var startFailure = new InvalidOperationException("start failed");
		await using var manager = new FailingStateMachineScopeManager(startFailure, new InvalidOperationException("cleanup failed"))
								  {
									  ServiceScopeFactory = await new ServiceCollection().BuildProvider().GetRequiredService<IServiceScopeFactory>(),
									  StateMachineCollection = Mock.Of<IStateMachineCollection>(),
									  TaskMonitor = new PassThroughTaskMonitor()
								  };
		var stateMachine = new RuntimeStateMachine(Mock.Of<IStateMachine>()) { SessionId = SessionId.FromString("failing-start-and-cleanup") };

		var thrown = await Assert.ThrowsAsync<Exception>(async () => await manager.Start(stateMachine, SecurityContext.Standard));

		Assert.AreSame(startFailure, thrown, $"The starter got \"{thrown.Message}\" instead of the failure of the start.");
	}

	[TestMethod]
	[Ignore("ExternalServiceScopeManager.Start: when the disposal of the scope after a failed start throws, the starter gets the exception of the disposal, and the failure of the start is lost")]
	public async Task ExternalServiceStart_FailsAndCleanupFails_StarterGetsTheFailureOfTheStart()
	{
		var startFailure = new InvalidOperationException("start failed");
		var services = new ServiceCollection();
		services.AddShared<FailingDisposal>(SharedWithin.Scope, static _ => new ValueTask<FailingDisposal>(new FailingDisposal()));
		services.AddShared<IExternalServiceController>(SharedWithin.Scope,
													   async serviceProvider =>
													   {
														   await serviceProvider.GetRequiredService<FailingDisposal>();

														   throw startFailure;
													   });
		await using var manager = new ExternalServiceScopeManager
								  {
									  ServiceScopeFactory = await services.BuildProvider().GetRequiredService<IServiceScopeFactory>(),
									  ExternalServiceCollection = Mock.Of<IExternalServiceCollection>(),
									  TaskMonitor = new PassThroughTaskMonitor()
								  };
		var invokeData = new InvokeData(InvokeId.FromString("failing-start-and-cleanup"), new FullUri("urn:service"), Source: null, RawContent: null, DataModelValue.Undefined, DataModelValue.Undefined);
		var externalServiceClass = new ExternalServiceClass(invokeData,
															Mock.Of<IEventDispatcher>(),
															Mock.Of<IStateMachineSessionId>(static value => value.SessionId == SessionId.FromString("parent")),
															Mock.Of<IStateMachineLocation>(),
															Mock.Of<ICaseSensitivity>(),
															Mock.Of<IEventScheduler>(),
															Mock.Of<IStateMachineInvokeData>(),
															Mock.Of<IStateMachineRuntimeData>());

		var thrown = await Assert.ThrowsAsync<Exception>(async () => await manager.Start(externalServiceClass, CancellationToken.None));

		Assert.AreSame(startFailure, thrown, $"The starter got \"{thrown.Message}\" instead of the failure of the start.");
	}

	private sealed class FailingStateMachineScopeManager(Exception startFailure, Exception cleanupFailure) : StateMachineScopeManager
	{
		protected override ValueTask<IStateMachineController> Start(Xtate.IoC.IServiceProvider serviceProvider, StateMachineClass stateMachineClass) => throw startFailure;

		protected override ValueTask Cleanup(StateMachineClass stateMachineClass, Exception? exception, bool isStarted) => throw cleanupFailure;
	}

	private sealed class PassThroughTaskMonitor : ITaskMonitor
	{
	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) { }

		public void Forget(ValueTask valueTask, string? operation) { }

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) { }

	#endregion
	}

	private sealed class FailingDisposal : IAsyncDisposable
	{
	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => throw new InvalidOperationException("disposal failed");

	#endregion
	}
}
