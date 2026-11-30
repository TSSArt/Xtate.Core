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

using System.Threading;

namespace Xtate.Core.Test;

/// <summary>
///     A change of something a test observes. The owner raises it after every change; a test waits until its condition
///     holds, checked at once and after every change, and never sleeps.
/// </summary>
internal sealed class Signal
{
	private TaskCompletionSource _next = NewSource();

	private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	public void Raise() => Interlocked.Exchange(ref _next, NewSource()).TrySetResult();

	/// <summary>Waits until the condition holds; fails with <paramref name="what" /> when the time is up.</summary>
	public Task WaitFor(Func<bool> condition, Func<string> what) => WaitFor(() => Task.FromResult(condition()), what);

	public async Task WaitFor(Func<Task<bool>> condition, Func<string> what)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

		while (true)
		{
			// Taken before the condition is checked, so a change in between is not missed.
			var next = Volatile.Read(ref _next).Task;

			if (await condition())
			{
				return;
			}

			try
			{
				await next.WaitAsync(timeout.Token);
			}
			catch (OperationCanceledException)
			{
				throw new AssertFailedException($"Timed out waiting for {what()}");
			}
		}
	}
}
