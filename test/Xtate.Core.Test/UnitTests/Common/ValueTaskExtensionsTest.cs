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

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class ValueTaskExtensionsTest
{
	[TestMethod]
	[ExcludeFromCodeCoverage]
	public void Forget_OnValueTask_ShouldNotThrow()
	{
		// Arrange
		var valueTask = new ValueTask(Task.CompletedTask);

		// Act; any exception fails the test.
		valueTask.Forget();
	}

	[TestMethod]
	[ExcludeFromCodeCoverage]
	public void Forget_OnCompletedValueTask_ShouldNotThrow()
	{
		// Arrange
		var valueTask = new ValueTask();

		// Act; any exception fails the test.
		valueTask.Forget();
	}

	[TestMethod]
	public void Forget_WithTaskMonitor_ShouldCallMonitor()
	{
		// Arrange
		var mockMonitor = new MockTaskMonitor();
		var valueTask = new ValueTask(Task.CompletedTask);

		// Act
		valueTask.Forget(mockMonitor);

		// Assert
		Assert.AreEqual(expected: 1, mockMonitor.ForgottenValueTasks.Count);
	}

	[TestMethod]
	public async Task WaitAsync_CompletedValueTask_ShouldCompleteImmediately()
	{
		// Arrange
		var valueTask = new ValueTask();
		using var cts = new CancellationTokenSource();

		// Act
		await valueTask.WaitAsync(cts.Token);
	}

	[TestMethod]
	public async Task WaitAsync_WithCancellationToken_ShouldWorkCorrectly()
	{
		// Arrange
		var completionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var valueTask = new ValueTask(completionSource.Task);
		using var cts = new CancellationTokenSource();

		// Act
		var waitTask = valueTask.WaitAsync(cts.Token);
		completionSource.SetResult();
		await waitTask;
	}

	[TestMethod]
	public async Task WaitAsync_CompleteValueTaskWithToken_ShouldNotCancelEarly()
	{
		// Arrange
		var taskCompletionSource = new TaskCompletionSource();
		taskCompletionSource.SetResult();
		var valueTask = new ValueTask(taskCompletionSource.Task);
		using var cts = new CancellationTokenSource();

		// Act
		await valueTask.WaitAsync(cts.Token);
	}

	[ExcludeFromCodeCoverage]
	private class MockTaskMonitor : ITaskMonitor
	{
		public List<ValueTask> ForgottenValueTasks { get; } = [];

	#region Interface ITaskMonitor

		public void Forget(Task task, string? operation) { }

		public void Forget(ValueTask valueTask, string? operation)
		{
			ForgottenValueTasks.Add(valueTask);
		}

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) { }

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

	#endregion
	}
}
