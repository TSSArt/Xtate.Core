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
///     Holds the value of one <see cref="Safe{T}" />. The service is asked for by the first call, not when the delegate is made, and
///     nobody waits for it: while it is being created, the value is <see langword="null" />. So a log record that is written
///     during the creation of a service neither waits for that service nor fails.
/// </summary>
[InstantiatedByIoC]
public sealed class SafeFactory<T>
{
	private static readonly Task<T?> Creating = new TaskCompletionSource<T?>().Task;

	private Task<T?>? _task;

	public required Func<ValueTask<T?>> Factory { private get; [SetByIoC] init; }

	[CalledByIoC]
	public Safe<T> GetValueFunc() => GetValue;

	private T? GetValue()
	{
		// Creating is there before the factory is called: a call that comes from inside the factory gets null and does not call it again.
		if (Interlocked.CompareExchange(ref _task, Creating, comparand: null) is null)
		{
			_task = CallFactory();
		}

		if (_task is not { IsCompleted: true } task || IsServiceMissed(task))
		{
			return default;
		}

		return task.GetAwaiter().GetResult();
	}

	private async Task<T?> CallFactory() => await Factory().ConfigureAwait(false);

	private static bool IsServiceMissed(Task task) => task.Exception?.InnerException is DependencyInjectionException ex && ex.GetBaseException() is MissedServiceException;
}
