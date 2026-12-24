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
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Persistence;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     The invoke data (<see cref="PersistedStateMachineInvokeData" />) and the runtime data
///     (<see cref="PersistedStateMachineRuntimeData" />) of a persisted state machine behave alike: a change is written
///     before it can be read, a write that fails changes nothing, and what was written is read back by the next
///     instance over the same storage.
/// </summary>
[TestClass]
public class PersistedStateMachineDataStoreTest
{
	private const string InvokeData = "invoke data";

	private const string RuntimeData = "runtime data";

	[TestMethod]
	[DataRow(InvokeData)]
	[DataRow(RuntimeData)]
	[Timeout(30000)]
	public async Task Change_IsNotReadableBeforeItIsWritten(string kind)
	{
		await using var storage = new TestTransactionalStorage();
		var data = await Open(kind, storage);
		await data.Set(property: "mode", value: "plan");

		var written = storage.HoldNextCheckPoint();
		var change = data.Set(property: "mode", value: "act").AsTask();
		await written.Started;

		Assert.IsFalse(change.IsCompleted, message: "The change returned before it was written.");
		Assert.AreEqual(expected: "plan", data.Get()["mode"].AsString(), message: "The change is readable before it is written.");

		written.Release();
		await change;

		Assert.AreEqual(expected: "act", data.Get()["mode"].AsString());
	}

	[TestMethod]
	[DataRow(InvokeData)]
	[DataRow(RuntimeData)]
	[Timeout(30000)]
	public async Task Changes_AreReadBackByTheNextInstanceOverTheSameStorage(string kind)
	{
		await using var storage = new TestTransactionalStorage();
		var first = await Open(kind, storage);
		await first.Set(property: "mode", value: "plan");
		await first.Set(property: "grants", value: "write");
		await first.Set(property: "mode", value: "act");

		var second = await Open(kind, storage);

		Assert.AreEqual(expected: "act", second.Get()["mode"].AsString());
		Assert.AreEqual(expected: "write", second.Get()["grants"].AsString());

		// The restored object goes on as the first one: a change keeps the other properties, and is read back again.
		await second.Set(property: "grants", value: "read");
		var third = await Open(kind, storage);

		Assert.AreEqual(expected: "act", third.Get()["mode"].AsString());
		Assert.AreEqual(expected: "read", third.Get()["grants"].AsString());
	}

	[TestMethod]
	[DataRow(InvokeData)]
	[DataRow(RuntimeData)]
	[Timeout(30000)]
	public async Task NothingWritten_NothingIsReadBack(string kind)
	{
		await using var storage = new TestTransactionalStorage();
		await Open(kind, storage);

		var second = await Open(kind, storage);

		Assert.IsTrue(second.Get().IsUndefined);
	}

	[TestMethod]
	[DataRow(InvokeData)]
	[DataRow(RuntimeData)]
	[Timeout(30000)]
	public async Task ChangeThatCannotBeWritten_FailsAndLeavesTheOldValue(string kind)
	{
		await using var storage = new TestTransactionalStorage();
		var data = await Open(kind, storage);
		await data.Set(property: "mode", value: "plan");

		storage.FailNextCheckPoint = true;

		await Assert.ThrowsExactlyAsync<IOException>(async () => await data.Set(property: "mode", value: "act"));
		Assert.AreEqual(expected: "plan", data.Get()["mode"].AsString());

		// The next change is written and read as if nothing had failed.
		await data.Set(property: "grants", value: "write");

		Assert.AreEqual(expected: "plan", data.Get()["mode"].AsString());
		Assert.AreEqual(expected: "write", data.Get()["grants"].AsString());

		var next = await Open(kind, storage);

		Assert.AreEqual(expected: "plan", next.Get()["mode"].AsString());
		Assert.AreEqual(expected: "write", next.Get()["grants"].AsString());
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task InvokeData_StartWithWhatTheMachineInherited_AndAChangeIsReadBackInItsPlace()
	{
		await using var storage = new TestTransactionalStorage();
		var inheritedInvokeData = DataModelValue.FromObject(new DataModelList { ["mode"] = "inherited" });
		var inherited = Mock.Of<IStateMachineInheritedInvokeData>(value => value.InheritedInvokeData == inheritedInvokeData);

		var first = new PersistedStateMachineInvokeData { Storage = storage, StateMachineInheritedInvokeData = inherited };
		await first.InitializeAsync();

		Assert.AreEqual(expected: "inherited", first.InvokeData["mode"].AsString());

		await first.SetInvokeDataProperty(property: "mode", value: "own");

		var second = new PersistedStateMachineInvokeData { Storage = storage, StateMachineInheritedInvokeData = inherited };
		await second.InitializeAsync();

		Assert.AreEqual(expected: "own", second.InvokeData["mode"].AsString());
	}

	private static async Task<Data> Open(string kind, ITransactionalStorage storage)
	{
		switch (kind)
		{
			case InvokeData:
				var invokeData = new PersistedStateMachineInvokeData { Storage = storage, StateMachineInheritedInvokeData = null };
				await invokeData.InitializeAsync();

				return new Data(invokeData.SetInvokeDataProperty, () => invokeData.InvokeData);

			case RuntimeData:
				var runtimeData = new PersistedStateMachineRuntimeData { Storage = storage };
				await runtimeData.InitializeAsync();

				return new Data(((IStateMachineRuntimeData)runtimeData).SetProperty, () => runtimeData.RuntimeData);

			default:
				throw new ArgumentOutOfRangeException(nameof(kind), kind, message: null);
		}
	}

	/// <summary>The invoke data or the runtime data of a state machine: both are set one property at a time and read whole.</summary>
	private sealed class Data(Func<string, DataModelValue, ValueTask> set, Func<DataModelValue> get)
	{
		public ValueTask Set(string property, DataModelValue value) => set(property, value);

		public DataModelValue Get() => get();
	}

	/// <summary>A storage that outlives what is opened over it; its next write can be held or made to fail.</summary>
	private sealed class TestTransactionalStorage : ITransactionalStorage
	{
		private readonly InMemoryStorage _storage = new(writeOnly: false);

		private HeldCheckPoint? _held;

		public bool FailNextCheckPoint { get; set; }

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

		public async ValueTask CheckPoint(int level)
		{
			if (FailNextCheckPoint)
			{
				FailNextCheckPoint = false;

				throw new IOException("The storage cannot be written.");
			}

			if (_held is { } held)
			{
				_held = null;

				await held.Wait();
			}
		}

		public ValueTask Shrink() => ValueTask.CompletedTask;

	#endregion

		/// <summary>The next write does not end before it is released.</summary>
		public HeldCheckPoint HoldNextCheckPoint() => _held = new HeldCheckPoint();
	}

	private sealed class HeldCheckPoint
	{
		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>Completes when the write began.</summary>
		public Task Started => _started.Task;

		public void Release() => _released.TrySetResult();

		public Task Wait()
		{
			_started.TrySetResult();

			return _released.Task;
		}
	}
}
