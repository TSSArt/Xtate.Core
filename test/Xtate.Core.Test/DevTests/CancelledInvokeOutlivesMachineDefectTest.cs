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
using Xtate.Core.Test.UnitTests;
using Xtate.DataTypes;
using Xtate.ExternalServices;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     The end of a machine cancels its invoke. Under load, the service of the invoke gets to its end only after the
///     machine is gone (here its record waits for that). The cancelled invoke has nothing to tell to anybody: the log has no
///     warning about an event that cannot be delivered.
/// </summary>
[TestClass]
public class CancelledInvokeOutlivesMachineDefectTest
{
	private const int InvokeFailedEventId = 14101;

	private const int InvokeEndedEventId = 14503;

	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null">
								     <state id="working"><invoke type="urn:test:cancelled-invoke-outlives-machine" /></state>
								   </scxml>
								   """;

	[TestMethod]
	[Timeout(30000)]
	public async Task CancelledInvokeThatEndsAfterItsMachine_IsNoWarning()
	{
		var machineGone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var invokeEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var started = new Started();
		var log = new RecordingLog
				  {
					  OnWrite = entry =>
								{
									if (entry.EventId == InvokeEndedEventId)
									{
										invokeEnded.TrySetResult();
									}

									return entry.EventId == InvokeFailedEventId ? new ValueTask(machineGone.Task) : default;
								}
				  };
		var sessionId = SessionId.FromString("cancelled-invoke-outlives-machine");
		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(log);
																					  services.AddConstant(started);
																					  services.AddType<WaitingService>();
																					  services.AddImplementation<WaitingService.Provider>().For<IExternalServiceProvider>();
																				  });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		_ = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await started.Task;

		await scopeManager.Destroy(sessionId);
		machineGone.SetResult();
		await invokeEnded.Task;

		Assert.AreEqual(expected: "", string.Join(separator: "; ", log.Entries.Where(static entry => entry.Level is Level.Warning or Level.Error).Select(static entry => entry.Message)));
	}

	private sealed class Started
	{
		private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Task Task => _started.Task;

		public void Set() => _started.TrySetResult();
	}

	[InstantiatedByIoC]
	private sealed class WaitingService : ExternalServiceBase
	{
		public required Started Started { private get; [SetByIoC] init; }

		protected override async ValueTask<DataModelValue> Execute()
		{
			Started.Set();

			await Task.Delay(Timeout.Infinite, DestroyToken);

			return DataModelValue.Null;
		}

		[InstantiatedByIoC]
		public class Provider() : ExternalServiceProviderBase<WaitingService>(type: "urn:test:cancelled-invoke-outlives-machine");
	}
}
