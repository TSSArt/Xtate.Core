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

using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.Interpreter.DependencyInjection;
using Xtate.IoC;
using Xtate.Scxml.Services;
using Xtate.Security.DependencyInjection;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor.DependencyInjection;

namespace Xtate.StateMachineHost.DependencyInjection;

[InstantiatedByIoC]
public class StateMachineProcessorModule : Module<ExternalServiceModule, EventSchedulerModule, StateMachineInterpreterModule, TaskMonitorModule, SecurityModule>
{
	protected override void AddServices()
	{
		Services.AddImplementation<ExternalCommunication>().For<IExternalCommunication>();

		Services.AddSharedImplementation<StateMachineScopeManager>(SharedWithin.Container).For<IStateMachineScopeManager>();
		Services.AddSharedType<StateMachineCollection>(SharedWithin.Container);
		Services.AddSharedType<StateMachineCache>(SharedWithin.Container);
		Services.AddSharedImplementation<StateMachineDispatcher>(SharedWithin.Container).For<IStateMachineDispatcher>();

		Services.AddFactory<StateMachineDestroyOnIdle>().For<INotifyStateChanged>();
		Services.AddSharedImplementation<StateMachineRuntimeController>(SharedWithin.Scope).For<IStateMachineController>();
		Services.AddSharedImplementation<StateMachineStatus>(SharedWithin.Scope).For<INotifyStateChanged>().For<IStateMachineStatus>();

		Services.AddSharedImplementation<ScxmlIoProcessor>(SharedWithin.Scope).For<IIoProcessor>().For<IEventRouter>();
		Services.AddImplementation<InternalEventDispatcher<Any>>().For<IInternalEventDispatcher<Any>>();
		Services.AddImplementation<ExternalEventDispatcher<Any>>().For<IExternalEventDispatcher<Any>>();

		Services.AddImplementation<DeadLetterQueue<Any>>().For<IDeadLetterQueue<Any>>();
		Services.AddSharedImplementation<Services.StateMachineHost>(SharedWithin.Container).For<IStateMachineHost>();
		Services.AddSharedType<StopRequest>(SharedWithin.Container);
	}
}
