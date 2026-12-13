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

using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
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
///     An invoke whose service cannot be created is an error of the machine (W3C SCXML, 6.4.1: the processor raises
///     <c>error.execution</c>), with or without persistence.
/// </summary>
[TestClass]
public class PersistedInvokeStartFailureDefectTest
{
	private const string ServiceType = "urn:test:invoke-start-failure";

	private const string Machine = """
							   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="working">
							     <state id="working">
							       <invoke type="urn:test:invoke-start-failure" />
							       <transition event="error" target="failed" />
							     </state>
							     <final id="failed"><onentry><log label="failed" /></onentry></final>
							   </scxml>
							   """;

	[TestMethod]
	[Timeout(60000)]
	public async Task InvokeThatFailsToStart_RaisesAnErrorWithoutPersistence()
	{
		var labels = new Labels();

		await using var container = Container.Create<StateMachineProcessorModule>(services => AddServices(services, labels));

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		_ = await scopeManager.Start(new ScxmlStringStateMachine(Machine), SecurityContext.Standard);

		await labels.WaitFor(label: "failed", count: 1);
	}

	[TestMethod]
	[Timeout(60000)]
	[Ignore("PersistedExternalServiceScopeManager.StartInternal returns the start exception inside ExternalServiceResult, and ExternalServiceManager.Start does not read it: with persistence the machine is not told, and waits for an answer that never comes")]
	public async Task InvokeThatFailsToStart_RaisesAnErrorWithPersistence()
	{
		var labels = new Labels();
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);

		await using var container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																									 {
																										 services.AddConstant(storageProvider);
																										 services.AddConstant(persistenceOptions);
																										 AddServices(services, labels);
																									 });

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		_ = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = SessionId.FromString("persisted-invoke-start-failure") }, SecurityContext.Standard);

		await labels.WaitFor(label: "failed", count: 1);
	}

	private static void AddServices(IServiceCollection services, Labels labels)
	{
		services.AddConstant<ILogController>(labels);
		services.AddType<FailingService>();
		services.AddImplementation<FailingService.Provider>().For<IExternalServiceProvider>();
	}

	[InstantiatedByIoC]
	private sealed class FailingService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<FailingService>(ServiceType);

		public FailingService() => throw new InvalidOperationException("The service cannot be created.");

		protected override ValueTask<DataModelValue> Execute() => default;
	}
}
