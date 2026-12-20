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
using Xtate.IoC.Tools;
using Xtate.IoC.Tools.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class StackSpanAndExistedFactoryCoverageTest
{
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
	public async Task ExistedGivesTheServiceThatWasCreatedBeforeIt()
	{
		await using var container = CreateContainer(services => services.AddSharedImplementationSync<Worker>(SharedWithin.Scope).For<IWorker>());
		var worker = await container.GetRequiredService<IWorker>();

		var existed = await container.GetRequiredService<Existed<IWorker>>();

		Assert.AreSame(worker, existed());
	}

	[TestMethod]
	public async Task ExistedGivesTheService_OnceItIsCreatedAfterIt()
	{
		await using var container = CreateContainer(services => services.AddSharedImplementationSync<Worker>(SharedWithin.Scope).For<IWorker>());
		var existed = await container.GetRequiredService<Existed<IWorker>>();

		Assert.IsNull(existed());

		var worker = await container.GetRequiredService<IWorker>();

		Assert.AreSame(worker, existed());
	}

	[TestMethod]
	public async Task ExistedGivesNull_WhileTheServiceIsBeingInitialized_AndTheServiceAfterIt()
	{
		var initialized = new TaskCompletionSource();
		await using var container = CreateContainer(services => services.AddShared<SlowWorker>(SharedWithin.Scope, _ => new SlowWorker(initialized.Task)));
		var existed = await container.GetRequiredService<Existed<SlowWorker>>();

		var request = container.GetRequiredService<SlowWorker>();

		Assert.IsNull(existed());
		Assert.IsNull(existed());

		initialized.SetResult();
		var worker = await request;

		// The delegate watches the initialization through a task of its own, which may complete a moment after the request does.
		SlowWorker? given;

		while ((given = existed()) is null)
		{
			await Task.Yield();
		}

		Assert.AreSame(worker, given);
	}

	[TestMethod]
	public async Task ExistedNeverCreatesTheService()
	{
		var calls = 0;
		await using var container = CreateContainer(services => services.AddShared<Worker>(SharedWithin.Scope, _ =>
																														  {
																															  calls ++;

																															  return new Worker();
																														  }));

		var existed = await container.GetRequiredService<Existed<Worker>>();

		Assert.IsNull(existed());
		Assert.AreEqual(expected: 0, calls);
	}

	[TestMethod]
	public async Task ExistedGivesNullForAServiceThatIsNotRegistered()
	{
		await using var container = CreateContainer(static _ => { });

		var existed = await container.GetRequiredService<Existed<IWorker>>();

		Assert.IsNull(existed());
	}

	[TestMethod]
	public async Task ExistedGivesNullToACallFromInsideTheCreationOfTheService()
	{
		object? inner = new();
		await using var container = CreateContainer(services => services.AddShared<Worker>(SharedWithin.Scope, async provider =>
																																		{
																																			var existed = await provider.GetRequiredService<Existed<Worker>>();
																																			inner = existed();

																																			return new Worker();
																																		}));

		await container.GetRequiredService<Worker>();

		Assert.IsNull(inner);
	}

	private static Container CreateContainer(Action<IServiceCollection> addServices) =>
		Container.Create(services =>
						 {
							 services.AddModule<ToolsModule>();
							 addServices(services);
						 });

	public interface IWorker;

	public sealed class Worker : IWorker;

	public sealed class SlowWorker(Task initialized) : IAsyncInitialization
	{
	#region Interface IAsyncInitialization

		public ValueTask InitializeAsync() => new(initialized);

	#endregion
	}
}
