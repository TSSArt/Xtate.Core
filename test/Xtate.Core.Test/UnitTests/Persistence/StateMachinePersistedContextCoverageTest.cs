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

// ReSharper disable MethodHasAsyncOverload

using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.Interpreter;
using Xtate.Interpreter.Model;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using TypeInfo = Xtate.Persistence.Internal.TypeInfo;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class StateMachinePersistedContextCoverageTest
{
	[TestMethod]
	public async Task InitializationCreatesControllersAndDelegatesStateCheckpointAndShrink()
	{
		var storage = new RecordingTransactionalStorage();
		var context = CreateContext(storage);

		await context.InitializeAsync();
		await context.InitializeAsync();
		var stateBucket = context.GetStateBucket();
		stateBucket.Add(key: "state-value", value: 42);
		context.DataModel["persisted"] = "value";

		//context.ActiveInvokes.Add(InvokeId.FromString("active-invoke"));
		await context.CheckPoint(level: 3);
		await context.Shrink();

		Assert.AreEqual(expected: 42, stateBucket.GetInt32("state-value"));
		Assert.AreEqual(expected: "value", context.DataModel["persisted"].AsString());
		Assert.AreEqual(expected: 3, storage.CheckPointLevels.Single());
		Assert.AreEqual(expected: 1, storage.ShrinkCount);

		context.Dispose();
		Assert.AreEqual(expected: 1, storage.DisposeCount);
		Assert.AreEqual(expected: 0, storage.DisposeAsyncCount);
	}

	[TestMethod]
	public async Task AsynchronousDisposalUsesStorageAsyncPathAfterInitialization()
	{
		var storage = new RecordingTransactionalStorage();
		var context = CreateContext(storage);
		await context.InitializeAsync();

		await context.DisposeAsync();

		Assert.AreEqual(expected: 0, storage.DisposeCount);
		Assert.AreEqual(expected: 1, storage.DisposeAsyncCount);
	}

	[TestMethod]
	public async Task InitializationRestoresCurrentInvokeIdToCompiledInvokeNode()
	{
		var storage = new RecordingTransactionalStorage();
		var invokeId = InvokeId.FromString(invokeId: "invoke", uniqueInvokeId: "unique-invoke");
		var sourceInvoke = CreateInvokeNode(documentId: 0);
		var firstContext = CreateContext(storage, new SingleEntityMap(sourceInvoke));
		await firstContext.InitializeAsync();
		sourceInvoke.CurrentInvokeId = invokeId;
		firstContext.ActiveInvokes.Add(sourceInvoke);

		var restoredInvoke = CreateInvokeNode(documentId: 0);
		var secondContext = CreateContext(storage, new SingleEntityMap(restoredInvoke));

		await secondContext.InitializeAsync();

		Assert.AreEqual(invokeId, restoredInvoke.CurrentInvokeId);
		Assert.IsTrue(secondContext.ActiveInvokes.Contains(restoredInvoke));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task InternalQueueNormalizesIncomingEventsToItsOwnPersistenceFormat(bool incompatibleStoreSupport)
	{
		var storage = new RecordingTransactionalStorage();
		var source = CreateContext(storage);
		await source.InitializeAsync();
		IIncomingEvent expected = new IncomingEvent
								  {
									  Name = EventName.ErrorExecution,
									  Type = EventType.Platform,
									  SendId = SendId.FromString("failed-send"),
									  Origin = new FullUri("urn:origin"),
									  OriginType = new FullUri("urn:processor"),
									  InvokeId = InvokeId.FromString(invokeId: "model", uniqueInvokeId: "unique-model"),
									  Data = "original failure",
									  Ancestor = new InvalidOperationException("original failure")
								  };

		if (incompatibleStoreSupport)
		{
			expected = new IncompatiblePersistedIncomingEvent(expected);
		}

		source.InternalQueue.Enqueue(expected);
		source.InternalQueue.Enqueue(new IncomingEvent { Name = EventName.FromString("raised.event"), Type = EventType.Internal });
		Assert.AreSame(expected, source.InternalQueue.Peek());

		var restored = CreateContext(storage);
		await restored.InitializeAsync();

		Assert.HasCount(expected: 2, restored.InternalQueue);
		var actual = restored.InternalQueue.Dequeue();
		Assert.IsInstanceOfType<PersistedIncomingEvent>(actual);
		Assert.AreEqual(expected.Name, actual.Name);
		Assert.AreEqual(expected.Type, actual.Type);
		Assert.AreEqual(expected.SendId, actual.SendId);
		Assert.AreEqual(expected.Origin, actual.Origin);
		Assert.AreEqual(expected.OriginType, actual.OriginType);
		Assert.AreEqual(expected.InvokeId, actual.InvokeId);
		Assert.AreEqual(expected.Data, actual.Data);

		var resumed = CreateContext(storage);
		await resumed.InitializeAsync();
		Assert.HasCount(expected: 1, resumed.InternalQueue);
		Assert.AreEqual(EventName.FromString("raised.event"), resumed.InternalQueue.Dequeue().Name);
	}

	[TestMethod]
	public void RestoreRestoresPersistedIncomingEvent()
	{
		var bucket = new Bucket(new InMemoryStorage(writeOnly: false));
		bucket.Add(Key.TypeInfo, TypeInfo.EventObject);
		bucket.AddEventName(Key.Name, EventName.FromString("persisted.event"));
		bucket.Add(Key.Type, EventType.External);

		var incomingEvent = PersistedIncomingEvent.Restore(bucket);

		Assert.AreEqual(expected: "persisted.event", incomingEvent.Name.ToString());
		Assert.AreEqual(EventType.External, incomingEvent.Type);
	}

	private static StateMachinePersistedContext CreateContext(ITransactionalStorage storage, IEntityMap? entityMap = null)
	{
		entityMap ??= new EmptyEntityMap();

		return new StateMachinePersistedContext
			   {
				   CaseSensitivity = Mock.Of<ICaseSensitivity>(static value => value.CaseInsensitive),
				   StateMachine = Mock.Of<IStateMachine>(static value => value.Name == "persisted-machine"),
				   IoProcessors = [],
				   XDataModelProperties = [],
				   StateMachineSessionId = Mock.Of<IStateMachineSessionId>(static value => value.SessionId == SessionId.FromString("persisted-session")),
				   InterpreterModel = Mock.Of<IInterpreterModel>(value => value.EntityMap == entityMap),
				   Storage = storage,
				   EventQueue = new PersistedEventQueue(new MemoryTransactionalStorage()) { Logger = Mock.Of<ILogger<PersistedEventQueue>>() }
			   };
	}

	private static InvokeNode CreateInvokeNode(int documentId)
	{
		var documentIds = new LinkedList<int>();
		var invoke = new InvokeNode(new DocumentIdNode(documentIds), Mock.Of<IInvoke>())
					 {
						 DataConverter = static () => new ValueTask<DataConverter>((DataConverter)null!)
					 };
		documentIds.Last!.Value = documentId;

		return invoke;
	}

	private sealed class IncompatiblePersistedIncomingEvent(IIncomingEvent incomingEvent) : IncomingEvent(incomingEvent), IStoreSupport
	{
	#region Interface IStoreSupport

		void IStoreSupport.Store(Bucket bucket) => throw new AssertFailedException("The internal queue must use its own persistence format.");

	#endregion
	}

	private sealed class SingleEntityMap(IEntity entity) : IEntityMap
	{
	#region Interface IEntityMap

		public bool TryGetEntityByDocumentId(int id, [MaybeNullWhen(false)] out IEntity result)
		{
			result = id == 0 ? entity : null;

			return result is not null;
		}

	#endregion
	}

	private sealed class EmptyEntityMap : IEntityMap
	{
	#region Interface IEntityMap

		public bool TryGetEntityByDocumentId(int id, [MaybeNullWhen(false)] out IEntity entity)
		{
			entity = null;

			return false;
		}

	#endregion
	}

	private sealed class RecordingTransactionalStorage : ITransactionalStorage
	{
		private readonly InMemoryStorage _storage = new(writeOnly: false);

		public List<int> CheckPointLevels { get; } = [];

		public int ShrinkCount { get; private set; }

		public int DisposeCount { get; private set; }

		public int DisposeAsyncCount { get; private set; }

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync()
		{
			DisposeAsyncCount++;
			_storage.Dispose();

			return ValueTask.CompletedTask;
		}

	#endregion

	#region Interface IDisposable

		public void Dispose()
		{
			DisposeCount++;
			_storage.Dispose();
		}

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => _storage.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _storage.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => _storage.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => _storage.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public ValueTask CheckPoint(int level)
		{
			CheckPointLevels.Add(level);

			return ValueTask.CompletedTask;
		}

		public ValueTask Shrink()
		{
			ShrinkCount++;

			return ValueTask.CompletedTask;
		}

	#endregion
	}
}
