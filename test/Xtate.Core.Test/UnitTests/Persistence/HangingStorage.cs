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

using Xtate.Persistence;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>A storage whose next check point does not end until it is released.</summary>
internal sealed class HangingStorage(ITransactionalStorage inner) : ITransactionalStorage
{
	private readonly TaskCompletionSource _hangs = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private bool _hang;

	public Task Hangs => _hangs.Task;

#region Interface IAsyncDisposable

	public ValueTask DisposeAsync() => inner.DisposeAsync();

#endregion

#region Interface IDisposable

	public void Dispose() => inner.Dispose();

#endregion

#region Interface IStorage

	public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => inner.Get(key);

	public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => inner.Set(key, value);

	public void Remove(ReadOnlySpan<byte> key) => inner.Remove(key);

	public void RemoveAll(ReadOnlySpan<byte> prefix) => inner.RemoveAll(prefix);

#endregion

#region Interface ITransactionalStorage

	public async ValueTask CheckPoint(int level)
	{
		if (_hang)
		{
			_hang = false;
			_hangs.SetResult();

			await _released.Task;
		}

		await inner.CheckPoint(level);
	}

	public ValueTask Shrink() => inner.Shrink();

#endregion

	public void Hang() => _hang = true;

	public void Release() => _released.SetResult();
}
