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

// ReSharper disable MethodHasAsyncOverload
// ReSharper disable AccessToDisposedClosure

using System.Threading;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class LazyTaskCoverageTest
{
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task CancellationPreservesCallerTokenAndLateFactoryFailureRemainsObserved(bool factoryFaults)
	{
		using var cancellation = new CancellationTokenSource();
		var factory = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		Task? observed = null;
		var monitor = new Mock<ITaskMonitor>();
		monitor.Setup(value => value.Forget(It.IsAny<ValueTask>(), It.IsAny<string?>())).Callback<ValueTask, string?>((value, _) => observed = value.AsTask());
		var lazy = new LazyTask<int>(() => new ValueTask<int>(factory.Task), monitor.Object, cancellation.Token);
		var result = lazy.Task;
		cancellation.Cancel();
		var canceled = await Assert.ThrowsAsync<OperationCanceledException>(async () => await result);
		Assert.AreEqual(cancellation.Token, canceled.CancellationToken);
		Assert.IsNotNull(observed);

		if (factoryFaults)
		{
			var failure = new InvalidOperationException("late factory failure");
			factory.SetException(failure);
			Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await observed));
		}
		else
		{
			Assert.IsTrue(factory.TrySetCanceled(cancellation.Token));
			await observed;
		}
	}

	[TestMethod]
	public async Task TaskStartsFactoryOnlyOnceAndReturnsSharedTask()
	{
		var calls = 0;
		var lazyTask = new LazyTask<int>(async () =>
										 {
											 await Task.Yield();
											 Interlocked.Increment(ref calls);

											 return 42;
										 });

		var first = lazyTask.Task;
		var second = lazyTask.Task;

		Assert.AreSame(first, second);
		Assert.AreEqual(expected: 42, await first);
		Assert.AreEqual(expected: 1, calls);
	}

	[TestMethod]
	public async Task TaskPropagatesFactoryException()
	{
		var expected = new InvalidOperationException("factory failed");
		var lazyTask = new LazyTask<int>(() => throw expected);

		var actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>([ExcludeFromCodeCoverage] async () => await lazyTask.Task);

		Assert.AreSame(expected, actual);
	}

	[TestMethod]
	public async Task TaskIsCancelledWhenTokenIsCancelledBeforeFactoryCompletes()
	{
		using var cancellationTokenSource = new CancellationTokenSource();
		var enteredFactory = new TaskCompletionSource();
		var releaseFactory = new TaskCompletionSource();
		var lazyTask = new LazyTask<int>(
			async () =>
			{
				enteredFactory.SetResult();
				await releaseFactory.Task;

				return 42;
			},
			taskMonitor: null,
			cancellationTokenSource.Token);

		var task = lazyTask.Task;
		await enteredFactory.Task;

		cancellationTokenSource.Cancel();
		releaseFactory.SetResult();

		await Assert.ThrowsExactlyAsync<TaskCanceledException>([ExcludeFromCodeCoverage] async () => await task);
		Assert.IsTrue(task.IsCanceled);
	}

	/// <summary>
	///     The factory ends because of the cancellation, before the task itself is told of it: the task is cancelled all
	///     the same.
	/// </summary>
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task FactoryThatAnswersTheCancellation_LeavesTheTaskCancelled(bool returns)
	{
		using var cancellation = new CancellationTokenSource();
		var lazyTask = new LazyTask<int>(
			async () =>
			{
				// Registered after the task itself, so told first; what follows runs before the task is told.
				var cancelled = new TaskCompletionSource<bool>();
				cancellation.Token.Register(() => cancelled.SetResult(true));
				await cancelled.Task.ConfigureAwait(false);

				return returns ? 1 : throw new InvalidOperationException("ended by the cancellation");
			}, Mock.Of<ITaskMonitor>(), cancellation.Token);

		var task = lazyTask.Task;
		cancellation.Cancel();

		var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => task);
		Assert.AreEqual(cancellation.Token, exception.CancellationToken);
	}

	[TestMethod]
	public async Task TaskUsesFactoryOperationCanceledExceptionToken()
	{
		using var cancellationTokenSource = new CancellationTokenSource();
		var lazyTask = new LazyTask<int>(() => throw new OperationCanceledException(cancellationTokenSource.Token));

		await Assert.ThrowsExactlyAsync<TaskCanceledException>([ExcludeFromCodeCoverage] async () => await lazyTask.Task);
		Assert.IsTrue(lazyTask.Task.IsCanceled);
	}
}
