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
using System.Threading;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A storage provider for tests of a crash. A copy of it holds what was written to the streams by the check points
///     made so far, as a process started after a crash finds it: nothing that was only in memory is there.
/// </summary>
internal sealed class CrashStorage : IStorageProvider
{
	private readonly Signal _changed = new();

	private readonly SemaphoreSlim _gate = new(initialCount: 1, maxCount: 1);

	private readonly ConcurrentDictionary<(string Partition, string? Section, string Key), MemoryStream> _streams;

	private string? _countedKey;

	private string? _countedPartition;

	private Func<string>? _observed;

	public CrashStorage() => _streams = new ConcurrentDictionary<(string Partition, string? Section, string Key), MemoryStream>();

	private CrashStorage(IEnumerable<KeyValuePair<(string Partition, string? Section, string Key), MemoryStream>> streams) =>
		_streams = new ConcurrentDictionary<(string Partition, string? Section, string Key), MemoryStream>(streams);

	/// <summary>The copies taken after each counted check point, in the order of the check points.</summary>
	private List<CrashStorage> Copies { get; } = [];

	/// <summary>What the test had observed when the copy with the same index was taken.</summary>
	private List<string> Observed { get; } = [];

#region Interface IStorageProvider

	public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
	{
		var stream = _streams.GetOrAdd((partition ?? "", section, key), static _ => new MemoryStream());

		var streamStorage = new StreamStorage(stream, disposeStream: false)
							{
								InMemoryStorageFactory = static writeOnly => new InMemoryStorage(writeOnly),
								InMemoryStorageBaselineFactory = static memory => new InMemoryStorage(memory.Span),
								Logger = Mock.Of<ILogger<StreamStorage>>()
							};

		await _gate.WaitAsync();

		try
		{
			await streamStorage.InitializeAsync();
		}
		finally
		{
			_gate.Release();
		}

		return new Storage(this, streamStorage, partition ?? "", section, key);
	}

	public async ValueTask RemoveTransactionalStorage(string? partition, string? section, string key)
	{
		await _gate.WaitAsync();

		try
		{
			_streams.TryRemove((partition ?? "", section, key), out _);
		}
		finally
		{
			_gate.Release();
		}

		_changed.Raise();
	}

	public async ValueTask RemoveAllTransactionalStorage(string? partition, string? section)
	{
		await _gate.WaitAsync();

		try
		{
			foreach (var id in _streams.Keys.Where(id => id.Partition == (partition ?? "") && (section is null || id.Section == section)).ToArray())
			{
				_streams.TryRemove(id, out _);
			}
		}
		finally
		{
			_gate.Release();
		}

		_changed.Raise();
	}

#endregion

	/// <summary>
	///     Takes a copy after every check point of one storage of the root (key "ctx": the context of a state machine),
	///     and notes what the test had observed by then.
	/// </summary>
	public void CopyAfterEachCheckPointOf(string partition, string key, Func<string> observed)
	{
		_countedPartition = partition;
		_countedKey = key;
		_observed = observed;
	}

	/// <summary>
	///     What a process started after a crash finds, when the crash came right after the first check point at which the
	///     test had observed exactly this.
	/// </summary>
	public CrashStorage CopyTakenWhen(string observed)
	{
		lock (Copies)
		{
			var index = Observed.IndexOf(observed);

			if (index < 0)
			{
				throw new AssertFailedException(
					$"No check point was made when the test had observed '{observed}'. Check points were made at: {string.Join(separator: " | ", Observed.Select(static item => $"'{item}'"))}");
			}

			return Copies[index];
		}
	}

	public bool ContainsPartition(string partition) => _streams.Keys.Any(id => id.Partition == partition);

	public bool ContainsAnyPartitionOtherThan(string partition) => _streams.Keys.Any(id => id.Partition != partition);

	public Task WaitForRemoval(string partition) => _changed.WaitFor(() => !ContainsPartition(partition), () => $"the removal of {partition}");

	/// <summary>The number of bytes written to the stream of a storage of the root.</summary>
	public long Size(string partition, string key) => _streams.TryGetValue((partition, null, key), out var stream) ? stream.Length : 0;

	/// <summary>What a process started now would find.</summary>
	public async Task<CrashStorage> Copy()
	{
		await _gate.WaitAsync();

		try
		{
			return CopyStreams();
		}
		finally
		{
			_gate.Release();
		}
	}

	private CrashStorage CopyStreams() => new(_streams.Select(static pair => new KeyValuePair<(string Partition, string? Section, string Key), MemoryStream>(pair.Key, Clone(pair.Value))));

	private static MemoryStream Clone(MemoryStream stream)
	{
		var clone = new MemoryStream();
		var bytes = stream.ToArray();
		clone.Write(bytes, offset: 0, bytes.Length);
		clone.Position = 0;

		return clone;
	}

	private sealed class Storage(
		CrashStorage owner,
		StreamStorage storage,
		string partition,
		string? section,
		string key) : ITransactionalStorage
	{
	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync() => storage.DisposeAsync();

	#endregion

	#region Interface IDisposable

		public void Dispose() => storage.Dispose();

	#endregion

	#region Interface IStorage

		public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => storage.Get(key);

		public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => storage.Set(key, value);

		public void Remove(ReadOnlySpan<byte> key) => storage.Remove(key);

		public void RemoveAll(ReadOnlySpan<byte> prefix) => storage.RemoveAll(prefix);

	#endregion

	#region Interface ITransactionalStorage

		public async ValueTask CheckPoint(int level)
		{
			await owner._gate.WaitAsync();

			try
			{
				await storage.CheckPoint(level);

				if (key == owner._countedKey && section is null && partition == owner._countedPartition)
				{
					lock (owner.Copies)
					{
						owner.Copies.Add(owner.CopyStreams());
						owner.Observed.Add(owner._observed?.Invoke() ?? "");
					}
				}
			}
			finally
			{
				owner._gate.Release();
			}
		}

		public async ValueTask Shrink()
		{
			await owner._gate.WaitAsync();

			try
			{
				await storage.Shrink();
			}
			finally
			{
				owner._gate.Release();
			}
		}

	#endregion
	}
}
