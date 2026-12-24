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
using Xtate.IoC.AncestorTracker;
using Xtate.IoC.AncestorTracker.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Common;

/// <summary>
///     The tracker keeps the chain of ancestors in the execution context of whoever asks for a service, and leaves it
///     as it was.
/// </summary>
[TestClass]
public class AncestorTrackerExecutionContextTest
{
	private static readonly AsyncLocal<string?> Ambient = new();

	[TestMethod]
	public async Task ValueAFactorySets_StaysWhenTheServiceIsCreated()
	{
		await using var container = Container.Create<AncestorTrackerModule>(static services =>
																			{
																				services.AddTypeSync<Outer>();
																				services.AddTypeSync<SetsAmbient>();
																			});

		Ambient.Value = "before";

		_ = container.GetRequiredServiceSync<Outer>();

		Assert.AreEqual(expected: "set by the factory", Ambient.Value);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ServiceCreatedAfterADependencyEndedOnAnotherThread_KnowsItsAncestor()
	{
		var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		await using var container = Container.Create<AncestorTrackerModule>(services =>
																			{
																				services.AddConstant(pending);
																				services.AddType<SlowParent>();
																				services.AddType<Slow>();
																				services.AddType<LateChild>();
																			});

		Ambient.Value = "of the caller";
		var creating = container.GetRequiredService<SlowParent>();

		Assert.IsFalse(creating.IsCompleted);

		pending.SetResult(true);
		var parent = await creating;

		Assert.AreSame(parent, parent.Child.Ancestor());
		Assert.AreEqual(expected: "of the caller", Ambient.Value);
	}

	[TestMethod]
	public async Task CallerThatSuppressedTheFlow_GetsServicesThatKnowTheirAncestor()
	{
		await using var container = Container.Create<AncestorTrackerModule>(static services =>
																			{
																				services.AddType<PlainParent>();
																				services.AddType<PlainChild>();
																			});

		ValueTask<PlainParent> creating;

		using (ExecutionContext.SuppressFlow())
		{
			creating = container.GetRequiredService<PlainParent>();
		}

		var parent = await creating;

		Assert.AreSame(parent, parent.Child.Ancestor());
	}

#if NET
	[TestMethod]
	public async Task CreatedServices_LeaveTheExecutionContextOfTheCaller()
	{
		await using var container = Container.Create<AncestorTrackerModule>(static services =>
																			{
																				services.AddTypeSync<Parent>();
																				services.AddTypeSync<Child>();
																			});

		Ambient.Value = "any";
		var before = ExecutionContext.Capture();

		_ = container.GetRequiredServiceSync<Parent>();

		Assert.AreSame(before, ExecutionContext.Capture(), message: "Each service that changes the context back makes one more context.");
	}
#endif

	[InstantiatedByIoC]
	private class Outer
	{
		public required SetsAmbient Inner { get; [SetByIoC] init; }
	}

	[InstantiatedByIoC]
	private class SetsAmbient
	{
		public SetsAmbient() => Ambient.Value = "set by the factory";
	}

	[InstantiatedByIoC]
	private class Parent
	{
		public required Child Child { get; [SetByIoC] init; }
	}

	[InstantiatedByIoC]
	private class Child;

	[InstantiatedByIoC]
	private class PlainParent
	{
		public required PlainChild Child { get; [SetByIoC] init; }
	}

	[InstantiatedByIoC]
	private class PlainChild
	{
		public required Ancestor<PlainParent> Ancestor { get; [SetByIoC] init; }
	}

	[InstantiatedByIoC]
	private class SlowParent
	{
		// ReSharper disable once UnusedAutoPropertyAccessor.Local
		public required Slow Slow { get; [SetByIoC] init; }

		public required LateChild Child { get; [SetByIoC] init; }
	}

	[InstantiatedByIoC]
	private class Slow : IAsyncInitialization
	{
		public required TaskCompletionSource<bool> Pending { private get; [SetByIoC] init; }

	#region Interface IAsyncInitialization

		public async ValueTask InitializeAsync() => await Pending.Task;

	#endregion
	}

	[InstantiatedByIoC]
	private class LateChild
	{
		public required Ancestor<SlowParent> Ancestor { get; [SetByIoC] init; }
	}
}
