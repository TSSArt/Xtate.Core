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

using System.IO;
using System.Threading;
using Xtate.Persistence;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A storage provider over <see cref="CrashStorage" /> whose check points of the context ("ctx") and the event storage
///     ("evt") of a state machine fail once where a test asks, like a transient I/O error. The failed check point writes
///     nothing.
/// </summary>
internal sealed class FailingMachineStorage(CrashStorage inner) : IStorageProvider
{
	private const string ContextKey = "ctx";

	private const string EventsKey = "evt";

	private const string HostPartition = "host";

	private int _failContext;

	private int _failContextShrink;

	private int _failEvents;

	private int _failEventsAfterContext;

	private string? _failingPartition;

	private string? _sparedPartition;

#region Interface IStorageProvider

	public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
	{
		var storage = await inner.GetTransactionalStorage(partition, section, key);

		if (partition == HostPartition)
		{
			return storage;
		}

		return key switch
			   {
				   ContextKey => new Storage(storage, () => FailContextOnce(section ?? partition), ArmEventsFailure, () => FailOnce(ref _failContextShrink)),
				   EventsKey  => new Storage(storage, () => FailOnce(ref _failEvents), After: null, BeforeShrink: null),
				   _          => storage
			   };
	}

	public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => inner.RemoveTransactionalStorage(partition, section, key);

	public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => inner.RemoveAllTransactionalStorage(partition, section);

#endregion

	/// <summary>The next check point of a context is not written.</summary>
	public void FailNextContextCheckPoint() => Volatile.Write(ref _failContext, value: 1);

	/// <summary>The next check point of a context of another state machine than the root with this session is not written.</summary>
	public void FailNextContextCheckPointOfAnotherThan(SessionId sessionId)
	{
		Volatile.Write(ref _sparedPartition, "sm-" + sessionId);
		Volatile.Write(ref _failContext, value: 1);
	}

	/// <summary>The next check point of the context of the root with this session is not written.</summary>
	public void FailNextContextCheckPointOf(SessionId sessionId)
	{
		Volatile.Write(ref _failingPartition, "sm-" + sessionId);
		Volatile.Write(ref _failContext, value: 1);
	}

	/// <summary>The next shrink of a context fails.</summary>
	public void FailNextContextShrink() => Volatile.Write(ref _failContextShrink, value: 1);

	/// <summary>The first check point of an event storage after the next check point of a context is not written.</summary>
	public void FailEventsCheckPointAfterNextContextCheckPoint() => Volatile.Write(ref _failEventsAfterContext, value: 1);

	/// <summary>What a process started now would find.</summary>
	public Task<CrashStorage> Copy() => inner.Copy();

	private void ArmEventsFailure()
	{
		if (Interlocked.Exchange(ref _failEventsAfterContext, value: 0) == 1)
		{
			Volatile.Write(ref _failEvents, value: 1);
		}
	}

	private void FailContextOnce(string? machine)
	{
		if (machine != Volatile.Read(ref _sparedPartition) && (Volatile.Read(ref _failingPartition) ?? machine) == machine)
		{
			FailOnce(ref _failContext);
		}
	}

	private static void FailOnce(ref int flag)
	{
		if (Interlocked.Exchange(ref flag, value: 0) == 1)
		{
			throw new IOException("Transient storage failure.");
		}
	}

	private sealed class Storage(
		ITransactionalStorage Inner,
		Action Before,
		Action? After,
		Action? BeforeShrink) : ITransactionalStorage
	{
	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => Inner.DisposeAsync();

	#endregion

	#region Interface IDisposable

		public void Dispose() => Inner.Dispose();

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => Inner.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => Inner.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => Inner.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => Inner.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public async ValueTask CheckPoint(int level)
		{
			Before();

			await Inner.CheckPoint(level);

			After?.Invoke();
		}

		public ValueTask Shrink()
		{
			BeforeShrink?.Invoke();

			return Inner.Shrink();
		}

	#endregion
	}
}
