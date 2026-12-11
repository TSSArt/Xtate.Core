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

	private CancellationTokenRegistration _cancellationTokenRegistration;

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

			// ReSharper disable once PossiblyImpureMethodCallOnReadonlyVariable
			_cancellationTokenRegistration = _token.Register(static s => ((LazyTask<T>)s!).TokenCancelled(), this, useSynchronizationContext: false);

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
		DisposeCancellationRegistration();
	}

	private async ValueTask Execute()
	{
		Infra.NotNull(_taskCompletionSource);

		try
		{
			var result = await _factory().ConfigureAwait(false);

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
			if (!_taskCompletionSource.TrySetException(ex))
			{
				throw;
			}
		}
		finally
		{
			DisposeCancellationRegistration();
		}
	}

	/// <summary>
	///     The cancellation and the end of the factory may give up the registration at the same time, on two threads. The
	///     field is not cleared: a thread that reads it while the other one clears it would get a registration that is
	///     half cleared, and its <see cref="CancellationTokenRegistration.Dispose" /> would wait forever.
	/// </summary>
	private void DisposeCancellationRegistration() => _cancellationTokenRegistration.Dispose();
}
