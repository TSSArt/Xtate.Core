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

using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.TransformArgs.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.DependencyInjection;

/// <summary>
///     Persistence in which a state machine is in memory only while it has work. On top of
///     <see cref="PersistenceModule" />: when the host starts, it resumes only the trees that did not finish their work
///     (<see cref="OnDemandStateMachineHost" />), otherwise a state machine is started or resumed
///     (<see cref="ResumedStateMachine" />) when the host is asked to; a tree of state machines
///     (<see cref="StateMachineTree" />) is suspended on its own, apart from the host, when it is asked to or has no work
///     (<see cref="ISuspendOnIdleTimeout" />). <see cref="IStateMachineDirectory" /> is told where each state machine is
///     in memory, and <see cref="ISuspendedEventScheduler" /> gets the delayed events of a suspended one. Several hosts
///     may share the storage: then the host provides the directory and the scheduler they share. Without them the host
///     is its own (<see cref="LocalStateMachineDirectory" />, <see cref="LocalSuspendedEventScheduler" />). An event for a
///     state machine that is not in memory resumes its tree first; when the tree is in memory of another host, who
///     brought the event learns it
///     (<see cref="StateMachineInAnotherHostException" />).
/// </summary>
[InstantiatedByIoC]
public class OnDemandPersistenceModule : Module<PersistenceModule>
{
	protected override void AddServices()
	{
		Services.AddSharedType<StateMachineTreeCollection>(SharedWithin.Container);
		Services.AddType<StateMachineTree, SessionId>();

		Services.AddSharedImplementation<OnDemandStateMachineHost>(SharedWithin.Container).For<IPersistedStateMachineHost>().For<IStateMachineHost>();

		// Every machine and every invoke gets its tree and the suspend signal of that tree.
		Services.AddFactory<StateMachineTreeGetter>().For<StateMachineTree>().For<ISuspendSignal>();

		Services.AddSharedImplementation<OnDemandStateMachineScopeManager>(SharedWithin.Container)
				.For<IOnDemandStateMachineScopeManager>()
				.For<IPersistedStateMachineScopeManager>()
				.For<IStateMachineScopeManager>();
		Services.AddSharedImplementation<OnDemandStateMachineDispatcher>(SharedWithin.Container).For<IStateMachineDispatcher>();

		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineIncomingEvents).IfAncestor<OnDemandEventQueue>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineScheduledEvents).IfAncestor<OnDemandEventScheduler>();

		Services.AddSharedImplementation<OnDemandEventQueue>(SharedWithin.Scope).For<PersistedEventQueue>().For<IEventReader>().For<IEventDispatcher>().For<INotifyStateChanged>();
		Services.AddSharedImplementation<OnDemandEventScheduler>(SharedWithin.Scope).For<IEventScheduler>();
		Services.AddSharedImplementation<OnDemandExternalServiceController>(SharedWithin.Scope).For<IExternalServiceController>();
		Services.AddImplementation<OnDemandStateMachineExternalService>().For<StateMachineExternalService>();

		Services.AddSharedImplementation<OnDemandStateMachineController>(SharedWithin.Scope).For<IStateMachineController>();

		// A host that shares its state machines with other hosts provides the directory and the scheduler they share; another host is its own.
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.HostDirectory).IfAncestor<LocalStateMachineDirectory>();
		Services.AddSharedImplementation<LocalStateMachineDirectory>(SharedWithin.Container).For<IStateMachineDirectory>(Option.IfNotRegistered);
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.HostSuspendedEvents).IfAncestor<LocalSuspendedEventScheduler>();
		Services.AddSharedImplementation<LocalSuspendedEventScheduler>(SharedWithin.Container).For<ISuspendedEventScheduler>(Option.IfNotRegistered);
	}
}
