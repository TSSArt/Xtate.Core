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

using Xtate.TaskMonitor;

namespace Xtate;

public class LazyTask<T>
{
	private readonly Func<ValueTask<T>> _factory;

	private readonly ITaskMonitor? _taskMonitor;

	private readonly CancellationToken _token;

	private TaskCompletionSource<T>? _taskCompletionSource;

	public LazyTask(Func<ValueTask<T>> factory)
	{
		_factory = factory;
		_token = CancellationToken.None;
		_taskMonitor = null;
	}

	public LazyTask(Func<ValueTask<T>> factory, ITaskMonitor? taskMonitor, CancellationToken token)
	{
		_factory = factory;
		_token = token;
		_taskMonitor = token.CanBeCanceled ? taskMonitor : null;
	}

	public Task<T> Task
	{
		get
		{
			if (_taskCompletionSource is { } tcs)
			{
				return tcs.Task;
			}

			tcs = new TaskCompletionSource<T>();

			if (Interlocked.CompareExchange(ref _taskCompletionSource, tcs, comparand: null) is { } existedTcs)
			{
				return existedTcs.Task;
			}

			var valueTask = Execute();

			if (_taskMonitor is not null)
			{
				valueTask.Forget(_taskMonitor);
			}
			else
			{
				valueTask.Forget();
			}

			return tcs.Task;
		}
	}

	private void TokenCancelled()
	{
		Infra.NotNull(_taskCompletionSource);

		_taskCompletionSource.TrySetCanceled(_token);
	}

	/// <summary>
	///     The factory may end because of the cancellation before <see cref="TokenCancelled" /> is called: what it returned or
	///     threw then does not count.
	/// </summary>
	private void CancelIfRequested()
	{
		if (_token.IsCancellationRequested)
		{
			TokenCancelled();
		}
	}

	private async ValueTask Execute()
	{
		Infra.NotNull(_taskCompletionSource);

		try
		{
			// Only this method gives up the registration: once the token is cancelled, there is nothing left to give up.
			// ReSharper disable once PossiblyImpureMethodCallOnReadonlyVariable
			using var registration = _token.Register(static s => ((LazyTask<T>)s!).TokenCancelled(), this, useSynchronizationContext: false);

			var result = await _factory().ConfigureAwait(false);

			CancelIfRequested();

			_taskCompletionSource.TrySetResult(result);
		}
		catch (OperationCanceledException) when (_token.IsCancellationRequested)
		{
			_taskCompletionSource.TrySetCanceled(_token);
		}
		catch (OperationCanceledException ex)
		{
			_taskCompletionSource.TrySetCanceled(ex.CancellationToken);
		}
		catch (Exception ex)
		{
			CancelIfRequested();

			if (!_taskCompletionSource.TrySetException(ex))
			{
				throw;
			}
		}
	}
}
