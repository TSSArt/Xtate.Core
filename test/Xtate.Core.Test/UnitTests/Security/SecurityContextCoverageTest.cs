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

using Xtate.IoBoundTask;
using Xtate.IoBoundTask.Services;
using Xtate.IoC;
using Xtate.Security;
using Xtate.Security.DependencyInjection;
using Xtate.Security.Services;

namespace Xtate.Core.Test.UnitTests.Security;

[TestClass]
public class SecurityContextCoverageTest
{
	private const SecurityPermissions External = SecurityPermissions.LoadExternalResources | SecurityPermissions.SendExternalEvents;

	[TestMethod]
	public void PredefinedContextsHaveTheirPermissions()
	{
		Assert.AreEqual(SecurityPermissions.All, SecurityContext.FullAccess.Permissions);
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | External | SecurityPermissions.InvokeNetworkServices, SecurityContext.Standard.Permissions);
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks, SecurityContext.Restricted.Permissions);
		Assert.AreEqual(SecurityPermissions.None, SecurityContext.NoAccess.Permissions);
	}

	[TestMethod]
	public void IsGrantedNeedsEveryRequestedPermission()
	{
		Assert.IsTrue(SecurityContext.NoAccess.IsGranted(SecurityPermissions.None));
		Assert.IsTrue(SecurityContext.Standard.IsGranted(External));
		Assert.IsFalse(SecurityContext.Standard.IsGranted(External | SecurityPermissions.StartStateMachines));
		Assert.IsFalse(SecurityContext.Restricted.IsGranted(SecurityPermissions.LoadExternalResources));
	}

	[TestMethod]
	public void DemandRefusesAMissingPermissionAndNamesIt()
	{
		SecurityContext.Standard.Demand(External);

		var exception = Assert.ThrowsExactly<StateMachineSecurityException>([ExcludeFromCodeCoverage]() =>
																				SecurityContext.Restricted.Demand(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendExternalEvents));

		Assert.Contains(nameof(SecurityPermissions.SendExternalEvents), exception.Message);
		Assert.DoesNotContain(nameof(SecurityPermissions.RunIoBoundTasks), exception.Message);
	}

	[TestMethod]
	public void CreateGivesExactlyThePermissionsAndAllCoversEveryPermission()
	{
		Assert.AreSame(SecurityContext.FullAccess, SecurityContext.Create(SecurityPermissions.All));
		Assert.AreSame(SecurityContext.NoAccess, SecurityContext.Create(SecurityPermissions.None));
		Assert.AreEqual(External, SecurityContext.Create(External).Permissions);

		// All is every bit, so a permission that is added later is part of a context persisted with All.
		foreach (var permission in (SecurityPermissions[])Enum.GetValues(typeof(SecurityPermissions)))
		{
			Assert.IsTrue(SecurityContext.FullAccess.IsGranted(permission));
		}

		Assert.IsTrue(SecurityContext.FullAccess.IsGranted((SecurityPermissions)0x4000_0000));
		Assert.AreEqual(expected: "RunIoBoundTasks", SecurityContext.Restricted.ToString());
	}

	[TestMethod]
	public void RestrictGivesWhatBothHave()
	{
		Assert.AreSame(SecurityContext.FullAccess, SecurityContext.FullAccess.Restrict(SecurityContext.FullAccess));
		Assert.AreEqual(SecurityContext.Restricted.Permissions, SecurityContext.FullAccess.Restrict(SecurityContext.Restricted).Permissions);
		Assert.AreEqual(SecurityContext.Restricted.Permissions, SecurityContext.Restricted.Restrict(SecurityContext.Standard).Permissions);
		Assert.AreSame(SecurityContext.NoAccess, SecurityContext.NoAccess.Restrict(SecurityContext.Restricted));
		Assert.AreSame(SecurityContext.NoAccess, SecurityContext.Create(SecurityPermissions.StartStateMachines).Restrict(SecurityContext.Restricted));
	}

	[TestMethod]
	public void StartedStateMachineGetsWhatIsRequestedButNeverMoreThanTheStarter()
	{
		Assert.AreSame(SecurityContext.FullAccess, SecurityContext.FullAccess.CreateForStartedStateMachine(SecurityContext.FullAccess));
		Assert.AreEqual(SecurityContext.Standard.Permissions, SecurityContext.FullAccess.CreateForStartedStateMachine(SecurityContext.Standard).Permissions);
		Assert.AreEqual(SecurityContext.Restricted.Permissions, SecurityContext.FullAccess.CreateForStartedStateMachine(SecurityContext.Restricted).Permissions);

		var starter = SecurityContext.Create(SecurityPermissions.StartStateMachines | SecurityPermissions.RunIoBoundTasks);

		Assert.AreEqual(starter.Permissions, starter.CreateForStartedStateMachine(SecurityContext.FullAccess).Permissions);
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks, starter.CreateForStartedStateMachine(SecurityContext.Standard).Permissions);
	}

	[TestMethod]
	[DataRow(SecurityPermissions.All & ~SecurityPermissions.StartStateMachines)]
	[DataRow(SecurityPermissions.RunIoBoundTasks)]
	[DataRow(SecurityPermissions.None)]
	public void OnlyAContextWithThePermissionStartsAStateMachine(SecurityPermissions permissions)
	{
		var context = SecurityContext.Create(permissions);

		Assert.ThrowsExactly<StateMachineSecurityException>([ExcludeFromCodeCoverage]() => context.CreateForStartedStateMachine(SecurityContext.Restricted));
	}

	[TestMethod]
	public async Task GuardedIoBoundTaskRunsWorkWhenTheContextAllowsIt()
	{
		var ioBoundTask = new GuardedIoBoundTask { SchedulerLogger = Moq.Mock.Of<Xtate.Logging.ILogger<Xtate.IoBoundTask.Services.IoBoundTaskScheduler>>(), SecurityContext = SecurityContext.Restricted };

		Assert.AreSame(ioBoundTask.Factory, ioBoundTask.Factory);
		Assert.AreEqual(expected: 2, ioBoundTask.Factory.Scheduler!.MaximumConcurrencyLevel);
		Assert.AreEqual(expected: 5, await ioBoundTask.Factory.StartNew(static () => 5));
	}

	[TestMethod]
	public void GuardedAndDefaultIoBoundTasksGiveOutFactoriesWithTheSameOptions()
	{
		const TaskCreationOptions expected = TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler | TaskCreationOptions.RunContinuationsAsynchronously;

		TaskFactory[] factories = [new GuardedIoBoundTask { SchedulerLogger = Moq.Mock.Of<Xtate.Logging.ILogger<Xtate.IoBoundTask.Services.IoBoundTaskScheduler>>(), SecurityContext = SecurityContext.Standard }.Factory, new DefaultIoBoundTask() { SchedulerLogger = Moq.Mock.Of<Xtate.Logging.ILogger<Xtate.IoBoundTask.Services.IoBoundTaskScheduler>>() }.Factory];

		foreach (var factory in factories)
		{
			Assert.AreEqual(expected, factory.CreationOptions);
			Assert.AreEqual(TaskContinuationOptions.None, factory.ContinuationOptions);
			Assert.IsInstanceOfType<IoBoundTaskScheduler>(factory.Scheduler);
		}
	}

	[TestMethod]
	public void GuardedIoBoundTaskRefusesWithoutThePermission()
	{
		var ioBoundTask = new GuardedIoBoundTask { SchedulerLogger = Moq.Mock.Of<Xtate.Logging.ILogger<Xtate.IoBoundTask.Services.IoBoundTaskScheduler>>(), SecurityContext = SecurityContext.NoAccess };

		Assert.ThrowsExactly<StateMachineSecurityException>([ExcludeFromCodeCoverage]() => _ = ioBoundTask.Factory);
	}

	[TestMethod]
	public async Task ModuleGivesTheHostFullAccessAndEachScopeItsOwnContextAndThreads()
	{
		await using var container = Container.Create<SecurityModule>(static services => services.AddConstant<Xtate.Logging.Provider.ILogProvider>(new RecordingLog()));

		Assert.AreSame(SecurityContext.FullAccess, await container.GetRequiredService<SecurityContext>());

		var hostIoBoundTask = await container.GetRequiredService<IIoBoundTask>();

		Assert.IsInstanceOfType<GuardedIoBoundTask>(hostIoBoundTask);
		Assert.AreSame(hostIoBoundTask, await container.GetRequiredService<IIoBoundTask>());

		var scopeFactory = await container.GetRequiredService<IServiceScopeFactory>();

		await using var scope = scopeFactory.CreateScope(static services => services.AddConstant(SecurityContext.NoAccess));

		Assert.AreSame(SecurityContext.NoAccess, await scope.ServiceProvider.GetRequiredService<SecurityContext>());

		var scopeIoBoundTask = await scope.ServiceProvider.GetRequiredService<IIoBoundTask>();

		Assert.AreNotSame(hostIoBoundTask, scopeIoBoundTask);
		Assert.ThrowsExactly<StateMachineSecurityException>([ExcludeFromCodeCoverage]() => _ = scopeIoBoundTask.Factory);

		// A scope made from that one (as the scope of an invoked service is) has the same context.
		var nestedScopeFactory = await scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>();

		await using var nestedScope = nestedScopeFactory.CreateScope(static _ => { });

		Assert.AreSame(SecurityContext.NoAccess, await nestedScope.ServiceProvider.GetRequiredService<SecurityContext>());
	}
}
