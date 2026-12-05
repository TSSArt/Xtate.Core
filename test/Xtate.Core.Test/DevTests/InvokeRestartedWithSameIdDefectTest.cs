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
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A machine leaves the state of an invoke and enters it again before the cancelled invoke was cleaned up (under load,
///     the continuation that does it runs late; here its controller waits). The new invoke has the same id, and it must
///     start as the first one did.
/// </summary>
[TestClass]
public class InvokeRestartedWithSameIdDefectTest
{
	private const string ServiceType = "urn:test:invoke-restarted-with-same-id";

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="working">
								     <state id="working">
								       <invoke id="work" type="urn:test:invoke-restarted-with-same-id" />
								       <transition event="leave" target="resting" />
								       <transition event="error" target="failed" />
								     </state>
								     <state id="resting">
								       <onentry><log label="resting" /></onentry>
								       <transition event="enter" target="working" />
								     </state>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[Ignore(
		"An invoke started again with the id of a cancelled invoke that was not cleaned up yet fails: ExternalServiceScopeManager.Cancel removes only the scope, the old controller stays in ExternalServiceCollection until WaitAndCleanup runs after the controller ended, so SetController of the new invoke fails its assert (TryAdd), the machine gets an error event, and the Cleanup of the failed start unregisters the old invoke.")]
	public async Task TheInvokeStartsAgainWhileTheCancelledOneIsEnding()
	{
		var labels = new Labels();
		var runs = new Runs();
		var sessionId = SessionId.FromString("invoke-restarted-with-same-id");
		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogController>(labels);
																					  services.AddConstant(runs);
																					  services.AddType<WorkService>();
																					  services.AddImplementation<WorkService.Provider>().For<IExternalServiceProvider>();
																					  services.AddSharedImplementation<EndingSlowlyController>(SharedWithin.Scope).For<IExternalServiceController>();
																				  });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		_ = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await runs.WaitFor(count: 1, labels);

		try
		{
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("leave")) { Type = EventType.External }, CancellationToken.None);
			await labels.WaitFor(label: "resting", count: 1);
			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("enter")) { Type = EventType.External }, CancellationToken.None);

			await runs.WaitFor(count: 2, labels);
		}
		finally
		{
			runs.LetEnd();
		}

		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	private sealed class Runs
	{
		private readonly Signal _changed = new();

		private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private int _count;

		/// <summary>A cancelled invoke is cleaned up only when the test lets it.</summary>
		public Task End => _end.Task;

		public void Add()
		{
			Interlocked.Increment(ref _count);
			_changed.Raise();
		}

		public void LetEnd() => _end.TrySetResult();

		public Task WaitFor(int count, Labels labels) =>
			_changed.WaitFor(() => Volatile.Read(ref _count) >= count, () => $"run #{count}. Runs: {Volatile.Read(ref _count)}, failed: {labels.Count("failed")}");
	}

	[InstantiatedByIoC]
	private sealed class WorkService : ExternalServiceBase
	{
		[InstantiatedByIoC]
		public sealed class Provider() : ExternalServiceProviderBase<WorkService>(ServiceType);

		public required Runs Runs { private get; [SetByIoC] init; }

		protected override async ValueTask<DataModelValue> Execute()
		{
			Runs.Add();

			await Task.Delay(Timeout.Infinite, DestroyToken);

			return default;
		}
	}

	/// <summary>Reports the end of a cancelled invoke only when the test lets it, so its cleanup comes late.</summary>
	[InstantiatedByIoC]
	private sealed class EndingSlowlyController : ExternalServiceController
	{
		public required Runs Runs { private get; [SetByIoC] init; }

		protected override async ValueTask HandleExecutionException(Exception exception)
		{
			await Runs.End;

			await base.HandleExecutionException(exception);
		}
	}
}
