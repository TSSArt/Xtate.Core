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
	[Ignore("DeferredFactory.GetValue keeps its ValueTask in a nullable struct without synchronization: a caller on another thread sees it half written and gets null")]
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
