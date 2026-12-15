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
using Xtate.IoC;
using Xtate.IoC.AncestorTracker.Internal;
using Xtate.IoC.AncestorTracker.Services;
using Xtate.IoC.Tools;
using Xtate.IoC.Tools.Services;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class FactoryUtilitiesCoverageTest
{
	[TestMethod]
	public async Task DeferredFactoryInvokesFactoryOnceAndPreservesResult()
	{
		var invocationCount = 0;
		var value = new object();
		var factory = new DeferredFactory<object>
					  {
						  Factory = () =>
									{
										invocationCount++;

										return new ValueTask<object>(value);
									}
					  };
		var deferred = factory.GetValueFunc();

		var first = await deferred();
		var second = await deferred();

		Assert.AreSame(value, first);
		Assert.AreSame(first, second);
		Assert.AreEqual(expected: 1, invocationCount);
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task DeferredFactory_TwoCallersAtOnce_BothGetTheValue()
	{
		const int rounds = 300_000;

		using var barrier = new Barrier(participantCount: 2);
		var value = new object();
		var factories = Enumerable.Range(start: 0, rounds).Select(_ => new DeferredFactory<object> { Factory = () => new ValueTask<object>(value) }.GetValueFunc()).ToArray();

		var results = await Task.WhenAll(CountWrong(), CountWrong());

		Assert.AreEqual(expected: 0, results.Sum());

		Task<int> CountWrong() =>
			Task.Factory.StartNew(
				() =>
				{
					var wrong = 0;

					foreach (var deferred in factories)
					{
						barrier.SignalAndWait();

						if (!ReferenceEquals(value, deferred().AsTask().Result))
						{
							wrong++;
						}
					}

					return wrong;
				}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
	}

	[TestMethod]
	[DataRow("value")]
	[DataRow("task")]
	[DataRow("failure")]
	[DataRow("failed task")]
	public async Task DeferredFactory_CallersWhileTheFactoryRuns_GetItsResult(string outcome)
	{
		var token = CancellationToken.None;
		var calls = 0;
		var value = new object();
		var later = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
		using var entered = new ManualResetEventSlim();
		using var release = new ManualResetEventSlim();
		var deferred = new DeferredFactory<object> { Factory = Create }.GetValueFunc();

		var first = Task.Run(() => deferred().AsTask(), token);
		Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), token));

		// The factory is held, so both callers come while it runs.
		var second = deferred().AsTask();
		var third = deferred().AsTask();
		Assert.IsFalse(second.IsCompleted);
		Assert.IsFalse(third.IsCompleted);

		release.Set();

		if (outcome == "task")
		{
			later.SetResult(value);
		}
		else
		{
			later.TrySetException(new InvalidOperationException("later"));
		}

		foreach (var task in new[] { first, second, third, deferred().AsTask() })
		{
			if (outcome is "value" or "task")
			{
				Assert.AreSame(value, await task);
			}
			else
			{
				await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => task);
			}
		}

		Assert.AreEqual(expected: 1, calls);

		ValueTask<object> Create()
		{
			calls ++;
			entered.Set();
			release.Wait(token);

			return outcome switch
				   {
					   "value"   => new ValueTask<object>(value),
					   "failure" => throw new InvalidOperationException("at once"),
					   _         => new ValueTask<object>(later.Task)
				   };
		}
	}

	[TestMethod]
	[DataRow(true, DisplayName = "DeferredFactory cancelled at once")]
	[DataRow(false, DisplayName = "DeferredFactory cancelled later")]
	public async Task DeferredFactory_CancelledFactory_GivesACancelledTask(bool atOnce)
	{
		using var source = new CancellationTokenSource();
		source.Cancel();

		var deferred = new DeferredFactory<object> { Factory = Create }.GetValueFunc();
		var task = deferred().AsTask();

		var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => task);

		Assert.IsTrue(task.IsCanceled);
		Assert.AreEqual(source.Token, exception.CancellationToken);

		ValueTask<object> Create() => atOnce ? throw new OperationCanceledException(source.Token) : CreateLater();

		async ValueTask<object> CreateLater()
		{
			await Task.Yield();

			throw new OperationCanceledException(source.Token);
		}
	}

#if NET
	[TestMethod]
	public void DeferredFactory_OnlyTheFirstCallAllocates()
	{
		var value = new object();

		// The first round makes what belongs to the type.
		Assert.AreSame(value, Create()().Result);

		var deferred = Create();
		var first = deferred();
		var before = GC.GetAllocatedBytesForCurrentThread();
		var second = deferred();
		var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.AreEqual(expected: 0, allocated);
		Assert.AreSame(value, first.Result);
		Assert.AreSame(value, second.Result);

		Deferred<object> Create() => new DeferredFactory<object> { Factory = () => new ValueTask<object>(value) }.GetValueFunc();
	}
#endif

	[TestMethod]
	public void AncestorFactoryExposesCapturedValueAndRejectsNullCapture()
	{
		var tracker = new AncestorTracker();
		var factory = new AncestorFactory<object>(tracker);
		IAncestorConsumer<object> consumer = factory;
		var value = new object();

		Assert.IsNull(factory.GetValueFunc()());
		consumer.SetValue(value);
		Assert.AreSame(value, factory.GetValueFunc()());
		Assert.ThrowsExactly<MissedServiceException>([ExcludeFromCodeCoverage]() => consumer.SetValue(instance: null));
		Assert.IsFalse(tracker.IsAncestorTypeEquals(level: 0, typeof(object)));
	}
}
