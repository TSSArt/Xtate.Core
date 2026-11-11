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

using Xtate.IoC;
using Xtate.IoC.Tools.Services;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class StackSpanAndSafeFactoryCoverageTest
{
	[TestMethod]
	public async Task SafeFactoryReturnsNullForAnUnresolvableConstructorDependency()
	{
		var services = new ServiceCollection();
		services.AddType<NeedsMissingDependency>();
		var provider = services.BuildProvider();
		var factory = await SafeFactory<NeedsMissingDependency>.Constructor(async () => await provider.GetRequiredService<NeedsMissingDependency>());
		Assert.IsNull(factory.GetValueFunc()());
	}

	[TestMethod]
	public async Task SafeFactoryPropagatesApplicationFailures()
	{
		var failure = new InvalidOperationException("application failure");
		var actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
																					await SafeFactory<object>.Constructor(() => throw failure));
		Assert.AreSame(failure, actual);
	}

	[TestMethod]
	public void StackSpanUsesStackSignalForSmallLengthAndPoolForLargeLength()
	{
		var small = new StackSpan<int>(StackSpan<int>.MaxLengthInStack);

		Assert.IsTrue(!small);
		Assert.IsFalse(small ? true : false);
		Assert.AreEqual(StackSpan<int>.MaxLengthInStack, small);
		small.Dispose();
		Assert.ThrowsExactly<InvalidOperationException>([ExcludeFromCodeCoverage]() => ConvertSmallStackSpanToSpan());

		var requestedLength = StackSpan<int>.MaxLengthInStack + 1;
		var large = new StackSpan<int>(requestedLength);

		Assert.IsFalse(!large);
		Assert.IsTrue(large ? true : false);
		Assert.AreEqual(requestedLength, large);
		Span<int> span = large;
		Assert.AreEqual(requestedLength, span.Length);
		span[0] = 17;
		span[^1] = 29;
		Assert.AreEqual(expected: 17, span[0]);
		Assert.AreEqual(expected: 29, span[^1]);

		large.Dispose();
		large.Dispose();
	}

	private static void ConvertSmallStackSpanToSpan()
	{
		using var stackSpan = new StackSpan<int>(length: 1);
		Span<int> span = stackSpan;

		_ = span;
	}

	[TestMethod]
	public async Task SafeFactoryPreservesResolvedValueAndNullValue()
	{
		var value = new object();
		var valueFactory = await SafeFactory<object>.Constructor(() => new ValueTask<object?>(value));
		var nullFactory = await SafeFactory<object>.Constructor(static () => new ValueTask<object?>((object?)null));

		Assert.AreSame(value, valueFactory.GetValueFunc()());
		Assert.IsNull(nullFactory.GetValueFunc()());
	}

	public interface IMissingDependency;

	public sealed class NeedsMissingDependency(IMissingDependency dependency)
	{
		public IMissingDependency Dependency { get; } = dependency;
	}
}
