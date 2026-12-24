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
using Xtate.Core.Test.UnitTests.Persistence;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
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
///     An invoke whose service cannot be created is an error of the machine, with or without persistence
///     (<see cref="PersistedInvokeStartFailureDefectTest" />). The same holds for an invoke that a resumed machine starts
///     again: the machine is still in the state of the invoke, and an invoke that is neither running nor reported as
///     failed leaves it waiting for ever.
/// </summary>
[TestClass]
public class PersistedInvokeResumeStartFailureDefectTest
{
	private const int ResumeFailedEventId = 15901;

	private const string ServiceType = "urn:test:resumed-invoke-start-failure";

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="working">
								     <state id="working">
								       <invoke type="urn:test:resumed-invoke-start-failure" />
								       <transition event="error.invoke" target="failed" />
								     </state>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[Timeout(60000)]
	public async Task InvokeThatFailsToStartAgainAfterAResume_RaisesAnErrorInItsMachine()
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var labels = new Labels();
		var service = new ServiceSwitch();
		var sessionId = SessionId.FromString("resumed-invoke-start-failure");

		await using (var firstContainer = CreateContainer(storageProvider, labels, service, new LogRecorder<PersistedExternalServiceScopeManager>()))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
			await service.Running;

			var suspendControl = await firstContainer.GetRequiredService<IHostSuspendControl>();
			suspendControl.Suspend();
			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		Assert.AreEqual(expected: 0, labels.Count("failed"));

		service.CannotBeCreated = true;
		var recorder = new LogRecorder<PersistedExternalServiceScopeManager>();

		await using var secondContainer = CreateContainer(storageProvider, labels, service, recorder);
		var host = await secondContainer.GetRequiredService<IStateMachineHost>();
		await host.Start();

		// The start of the invoke failed, as the scenario asks for.
		await recorder.WaitFor(ResumeFailedEventId);

		await labels.WaitFor(label: "failed", count: 1);
	}

	private static Container CreateContainer(IStorageProvider storageProvider,
											 Labels labels,
											 ServiceSwitch service,
											 LogRecorder<PersistedExternalServiceScopeManager> recorder) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																			 services.AddConstant<ILogController>(labels);
																			 services.AddConstant<ILogger<PersistedExternalServiceScopeManager>>(recorder);
																			 services.AddConstant(service);
																			 services.AddType<WorkService>();
																			 services.AddImplementation<WorkService.Provider>().For<IExternalServiceProvider>();
																		 });

	/// <summary>Whether the service can be created, and whether it runs.</summary>
	private sealed class ServiceSwitch
	{
		private readonly TaskCompletionSource _running = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public bool CannotBeCreated { get; set; }

		public Task Running => _running.Task;

		public void Runs() => _running.TrySetResult();
	}

	/// <summary>Works until it is cancelled; cannot be created while the switch says so.</summary>
	[InstantiatedByIoC]
	private sealed class WorkService : ExternalServiceBase, IResumableExternalService
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<WorkService>(ServiceType);

		private readonly ServiceSwitch _serviceSwitch;

		public WorkService(ServiceSwitch serviceSwitch)
		{
			if (serviceSwitch.CannotBeCreated)
			{
				throw new InvalidOperationException("The service cannot be created.");
			}

			_serviceSwitch = serviceSwitch;
		}

	#region Interface IResumableExternalService

		public ValueTask RestoreExecutionState() => default;

	#endregion

		protected override async ValueTask<DataModelValue> Execute()
		{
			_serviceSwitch.Runs();

			await Task.Delay(Timeout.Infinite, DestroyToken);

			return default;
		}
	}
}
