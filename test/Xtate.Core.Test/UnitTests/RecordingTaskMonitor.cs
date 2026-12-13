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
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests;

/// <summary>
///     Keeps the tasks that the code forgets, so that a test can wait for the records that are written without being
///     awaited.
/// </summary>
internal sealed class RecordingTaskMonitor : ITaskMonitor
{
	private readonly ConcurrentQueue<Task> _tasks = new();

#region Interface ITaskMonitor

	public Task WaitAsync(Task task, CancellationToken token) => task;

	public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

	public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

	public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

	public void Forget(Task task, string? operation) => _tasks.Enqueue(task);

	public void Forget(ValueTask valueTask, string? operation) => _tasks.Enqueue(valueTask.AsTask());

	public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) => _tasks.Enqueue(valueTask.AsTask());

#endregion

	public Task WhenAll() => Task.WhenAll(_tasks.ToArray());
}
