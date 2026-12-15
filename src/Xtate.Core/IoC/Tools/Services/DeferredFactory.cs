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

namespace Xtate.IoC.Tools.Services;

/// <summary>
///     Holds the value of one <see cref="Deferred{T}" />. The factory is called once, by the first caller; every other
///     caller gets the same value or the same failure. Only the first call allocates.
/// </summary>
[InstantiatedByIoC]
public class DeferredFactory<T>
{
	private Task<T>? _task;

	public required Func<ValueTask<T>> Factory { private get; [SetByIoC] init; }

	[CalledByIoC]
	public Deferred<T> GetValueFunc() => GetValue;

	private ValueTask<T> GetValue() => new(_task ?? CallFactory());

	private Task<T> CallFactory()
	{
		// The task is there before the factory is called: a caller of another thread waits for it and does not call the factory again.
		var source = new TaskCompletionSource<T>();

		if (Interlocked.CompareExchange(ref _task, source.Task, comparand: null) is { } existing)
		{
			return existing;
		}

		_ = Complete(source);

		return source.Task;
	}

	private async Task Complete(TaskCompletionSource<T> source)
	{
		try
		{
			source.SetResult(await Factory().ConfigureAwait(false));
		}
		catch (OperationCanceledException ex)
		{
			source.SetCanceled(ex.CancellationToken);
		}
		catch (Exception ex)
		{
			source.SetException(ex);
		}
	}
}
