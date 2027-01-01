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

using System.IO;
using Xtate.DataModel;
using Xtate.DataModel.DependencyInjection;
using Xtate.Interpreter;
using Xtate.Interpreter.DependencyInjection;
using Xtate.Interpreter.Services;
using Xtate.IoC;
using Xtate.IoC.DependencyInjection;
using Xtate.IoC.TransformArgs.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.DependencyInjection;

[InstantiatedByIoC]
public class PersistenceModule : Module<StateMachineInterpreterModule, PersistenceInterpreterModelBuilderModule, DataModelHandlersModule, IoCModule, TransformArgsModule>
{
	protected override void AddServices()
	{
		Services.AddImplementationSync<InMemoryStorageNew, bool>().For<InMemoryStorage>().For<IStorage>();
		Services.AddImplementationSync<InMemoryStorageBaseline, ReadOnlyMemory<byte>>().For<InMemoryStorage>().For<IStorage>();
		Services.AddImplementation<StreamStorageNoRollback, Stream>().For<ITransactionalStorage>();
		Services.AddImplementation<StreamStorageWithRollback, Stream, int>().For<ITransactionalStorage>();

		Services.AddSharedImplementation<SuspendSignal>(SharedWithin.Container).For<IHostSuspendControl>().For<IHostSuspendSignal>();
		Services.AddSharedType<StateMachineTreeCollection>(SharedWithin.Container);
		Services.AddType<StateMachineTree, SessionId>();

		// Every machine and every invoke gets its tree and the suspend signal of that tree.
		Services.AddFactory<StateMachineTreeGetter>().For<StateMachineTree>().For<ISuspendSignal>();

		Services.AddType<InterpreterModelBuilder, IStateMachine, IDataModelHandler>();
		Services.AddType<ResumeExternalServiceClass, InvokeData>();

		Services.AddFactory<PersistedInterpreterModelGetter>().For<IInterpreterModel>(SharedWithin.Scope);

		Services.AddForwarding(Forward<IStorage, StorageType>.To<ITransactionalStorage>());

		Services.AddSharedType<StorageManager>(SharedWithin.Scope);
		Services.AddFactory<StorageManager>().For<ITransactionalStorage, StorageType>();

		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineDefinition).IfAncestor<PersistedInterpreterModelGetter>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineContext).IfAncestor<StateMachinePersistedContext>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineIncomingEvents).IfAncestor<PersistedEventQueue>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineScheduledEvents).IfAncestor<PersistedEventScheduler>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineExternalServices).IfAncestor<PersistedExternalServiceScopeManager>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineInvokeData).IfAncestor<PersistedStateMachineInvokeData>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.StateMachineRuntimeData).IfAncestor<PersistedStateMachineRuntimeData>();
		Services.ForService<ITransactionalStorage, StorageType>().UseArgValue(StorageType.HostContext).IfAncestor<PersistedStateMachineScopeManager>();
		Services.ForService<IStorage, StorageType>().UseArgValue(StorageType.StateMachineDefinition).IfAncestor<ResumedStateMachineGetter>();

		Services.AddSharedImplementation<StateMachinePersistingInterpreter>(SharedWithin.Scope).For<IStateMachineInterpreter>();
		Services.AddSharedImplementation<StateMachinePersistedContext>(SharedWithin.Scope).For<IStateMachinePersistenceContext>().For<IStateMachineContext>();
		Services.AddSharedImplementation<PersistedEventQueue>(SharedWithin.Scope).For<PersistedEventQueue>().For<IEventReader>().For<IEventDispatcher>();
		Services.AddSharedImplementation<PersistedStateMachineScopeManager>(SharedWithin.Container).For<IPersistedStateMachineScopeManager>().For<IStateMachineScopeManager>();
		Services.AddSharedImplementation<PersistedStateMachineDispatcher>(SharedWithin.Container).For<IStateMachineDispatcher>();
		Services.AddSharedImplementation<PersistedEventScheduler>(SharedWithin.Scope).For<IEventScheduler>();
		Services.AddSharedImplementation<PersistedStateMachineInvokeData>(SharedWithin.Scope).For<IStateMachineInvokeData>();
		Services.AddSharedImplementation<PersistedStateMachineRuntimeData>(SharedWithin.Scope).For<IStateMachineRuntimeData>();
		Services.AddType<KeptRoot>();
		Services.AddSharedImplementation<PersistedExternalServiceScopeManager>(SharedWithin.Scope).For<PersistedExternalServiceScopeManager>().For<IExternalServiceScopeManager>();
		Services.AddSharedImplementation<PersistedExternalServiceController>(SharedWithin.Scope).For<IExternalServiceController>();
		Services.AddImplementation<PersistedStateMachineExternalService>().For<StateMachineExternalService>();

		Services.AddSharedTypeSync<SharedMemoryStreams<Any>>(SharedWithin.Container);
		Services.AddImplementation<InMemoryStorageProvider>().For<IStorageProvider>(Option.IfNotRegistered);

		Services.AddSharedImplementation<PersistedStateMachineController>(SharedWithin.Scope).For<IStateMachineController>();

		Services.AddSharedImplementation<PersistedStateMachineHost>(SharedWithin.Container).For<IPersistedStateMachineHost>().For<IStateMachineHost>();
	}

	[InstantiatedByIoC]
	private class StreamStorageNoRollback(Stream stream) : StreamStorage(stream);

	[InstantiatedByIoC]
	private class StreamStorageWithRollback(Stream stream, int rollbackLevel) : StreamStorage(stream, rollbackLevel: rollbackLevel);

	[InstantiatedByIoC]
	private class InMemoryStorageNew(bool writeOnly) : InMemoryStorage(writeOnly);

	[InstantiatedByIoC]
	private class InMemoryStorageBaseline(ReadOnlyMemory<byte> baseline) : InMemoryStorage(baseline.Span);
}
