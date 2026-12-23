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

// ReSharper disable UseAwaitUsing

using System.Reflection;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Interpreter.Model;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class PersistedInterpreterModelGetterCoverageTest
{
	[TestMethod]
	public async Task SavingANewModelReplacesAnUnsupportedPersistedVersion()
	{
		using var storage = new TestTransactionalStorage();
		var bucket = new Bucket(storage);
		bucket.Add(Key.Version, value: 99);
		bucket.Add(key: "obsolete", value: "old value");
		var root = new StoredModelRoot();
		var model = Mock.Of<IInterpreterModel>(value => value.Root == root);
		var getter = new PersistedInterpreterModelGetter
					 {
						 StateMachineSessionId = Mock.Of<IStateMachineSessionId>(value => value.SessionId == SessionId.FromString("session")),
						 StateMachineLocation = null, StateMachineArguments = null, StateMachineHostData = null, TransactionalStorage = storage,
						 StateMachineInheritedInvokeData = Mock.Of<IStateMachineInheritedInvokeData>(value => value.InheritedInvokeData == "inherited"),
						 InterpreterModelBuilder = null!, ErrorProcessor = null!, Logger = Mock.Of<ILogger<PersistedInterpreterModelGetter>>()
					 };
		var save = typeof(PersistedInterpreterModelGetter).GetMethod(name: "SaveInterpreterModel", BindingFlags.Instance | BindingFlags.NonPublic)!;
		await (ValueTask)save.Invoke(getter, [model])!;
		Assert.AreEqual(expected: 1, bucket.GetInt32(Key.Version));
		Assert.IsNull(bucket.GetString("obsolete"));
		Assert.AreEqual(SessionId.FromString("session"), bucket.GetSessionId(Key.SessionId));
		Assert.AreEqual(expected: "inherited", bucket.GetDataModelValue(Key.InvokeData).AsString(), message: "the inherited invoke data are stored with the definition");
		Assert.IsTrue(bucket.TryGet(Key.StateMachineDefinition, out var definition));
		using var restored = new InMemoryStorage(definition.Span);
		Assert.AreEqual(expected: "new value", new Bucket(restored).GetString("fresh"));
	}

	[TestMethod]
	public void UnsupportedPersistedVersionIsRejected()
	{
		using var storage = new TestTransactionalStorage();
		new Bucket(storage).Add(Key.Version, value: 2);

		// ReSharper disable once AccessToDisposedClosure
		Assert.ThrowsExactly<PersistenceException>([ExcludeFromCodeCoverage]() => CreateGetter(storage, SessionId.FromString("session")));
	}

	[TestMethod]
	public void MismatchedPersistedSessionIsRejected()
	{
		using var storage = new TestTransactionalStorage();
		var bucket = new Bucket(storage);
		bucket.Add(Key.Version, value: 1);
		bucket.AddId(Key.SessionId, SessionId.FromString("stored-session"));

		// ReSharper disable once AccessToDisposedClosure
		Assert.ThrowsExactly<PersistenceException>([ExcludeFromCodeCoverage]() => CreateGetter(storage, SessionId.FromString("provided-session")));
	}

	[TestMethod]
	public void LocationAndArgumentsAreRestoredWithoutBuildingTheStateMachine()
	{
		using var storage = new TestTransactionalStorage();
		var sessionId = SessionId.FromString("session");
		var location = new Uri("https://example.test/state-machines/persisted.scxml");
		DataModelValue arguments = "persisted arguments";
		var bucket = new Bucket(storage);
		bucket.Add(Key.Version, value: 1);
		bucket.AddId(Key.SessionId, sessionId);
		bucket.Add(Key.Location, location);
		bucket.AddDataModelValue(Key.Arguments, arguments);
		var getter = CreateGetter(storage, sessionId);

		Assert.AreEqual(location, getter.GetStateMachineLocation().Location);
		Assert.AreEqual(arguments, getter.GetStateMachineArguments().Arguments);
	}

	[TestMethod]
	public void InheritedInvokeDataAreRestoredFromTheDefinitionStorage()
	{
		using var storage = new TestTransactionalStorage();
		var sessionId = SessionId.FromString("session");
		var bucket = new Bucket(storage);
		bucket.Add(Key.Version, value: 1);
		bucket.AddId(Key.SessionId, sessionId);
		bucket.AddDataModelValue(Key.InvokeData, item: "inherited");
		var data = new ResumedStateMachineData();
		_ = CreateGetter(storage, sessionId, data);

		Assert.AreEqual(expected: "inherited", data.InheritedInvokeData.AsString());
	}

	[TestMethod]
	public void MissingStateMachineDefinitionIsRejectedWhenRequested()
	{
		using var storage = new TestTransactionalStorage();
		var sessionId = SessionId.FromString("session");
		var bucket = new Bucket(storage);
		bucket.Add(Key.Version, value: 1);
		bucket.AddId(Key.SessionId, sessionId);
		var getter = CreateGetter(storage, sessionId);

		Assert.ThrowsExactly<PersistenceException>(getter.GetStateMachine);
	}

	private static ResumedStateMachineGetter CreateGetter(IStorage storage, SessionId sessionId, ResumedStateMachineData? data = null) =>
		new(Mock.Of<IStateMachineSessionId>(value => value.SessionId == sessionId), storage, static memory => new InMemoryStorage(memory.Span), data ?? new ResumedStateMachineData());

	private sealed class StoredModelRoot() : StateMachineNode(
												 new DocumentIdNode(null), new StateMachineEntity
																		   {
																			   Initial = new InitialNode(
																				   new DocumentIdNode(null),
																				   new InitialEntity { Transition = new TransitionNode(new DocumentIdNode(null), new TransitionEntity()) }),
																			   States = []
																		   }), IStoreSupport
	{
	#region Interface IStoreSupport

		public void Store(Bucket bucket) => bucket.Add(key: "fresh", value: "new value");

	#endregion
	}

	private sealed class TestTransactionalStorage : ITransactionalStorage
	{
		private readonly InMemoryStorage _storage = new(writeOnly: false);

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync()
		{
			Dispose();

			return ValueTask.CompletedTask;
		}

	#endregion

	#region Interface IDisposable

		public void Dispose() => _storage.Dispose();

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => _storage.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _storage.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => _storage.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => _storage.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public ValueTask CheckPoint(int level) => ValueTask.CompletedTask;

		public ValueTask Shrink() => ValueTask.CompletedTask;

	#endregion
	}
}
