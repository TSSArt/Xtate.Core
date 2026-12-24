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
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

/// <summary>The lifecycle of a machine is written at Info by the scope manager: start and end with the outcome.</summary>
[TestClass]
public class MachineLifecycleLogTest
{
	private const int EventsDiscardedEventId = 14203;

	private const string Waiting = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								     <state id="waiting"><transition event="go" target="done"/></state>
								     <final id="done"/>
								   </scxml>
								   """;

	[TestMethod]
	public async Task MachineThatRunsToTheEnd_WritesStartAndEndAtInfo()
	{
		var records = await Run(
			scxml: """
				   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
				     <final id="done"/>
				   </scxml>
				   """,
			SessionId.FromString("lifecycle-session"));

		var starting = records.Single(static record => record.Source == typeof(StateMachineScopeManager) && record.Message!.StartsWith(value: "State machine is starting", StringComparison.Ordinal));
		var ended = records.Single(static record => record.Source == typeof(StateMachineScopeManager) && record.Message!.StartsWith(value: "State machine ended", StringComparison.Ordinal));

		Assert.AreEqual(Level.Info, starting.Level);
		Assert.Contains(substring: "lifecycle-session", starting.Message!);
		Assert.AreEqual(Level.Info, ended.Level);
		Assert.Contains(substring: "completed", ended.Message!);
	}

	[TestMethod]
	public async Task MachineThatIsDestroyed_WritesTheEndWithTheDestroyedOutcome()
	{
		var provider = new RecordingLogProvider();
		var sessionId = SessionId.FromString("destroyed-session");

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(provider));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = sessionId }, SecurityContext.Standard);

		await scopeManager.Destroy(sessionId);
		await Assert.ThrowsAsync<StateMachineDestroyedException>(async () => await result.GetResult());

		var ended = provider.Records.Single(static record => record.Source == typeof(StateMachineScopeManager) && record.Message!.StartsWith(value: "State machine ended", StringComparison.Ordinal));

		Assert.AreEqual(Level.Info, ended.Level);
		Assert.Contains(substring: "destroyed", ended.Message!);
		Assert.IsFalse(provider.Records.Any(static record => record.Level == Level.Error));
	}

	/// <summary>
	///     A pending delayed send is dropped by the end of the machine; the scope is disposed while that is written, and
	///     the end of the machine must not fail because of it.
	/// </summary>
	[TestMethod]
	public async Task MachineWithADelayedSendPending_EndsWithoutAFailureOfTheDisposal()
	{
		var provider = new RecordingLogProvider();
		var sessionId = SessionId.FromString("pending-session");

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(provider));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Start(
			new ScxmlStringStateMachine(
				"""
				<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
				  <state id="waiting">
				    <onentry><send event="later" delay="60s"/></onentry>
				    <transition event="go" target="done"/>
				  </state>
				  <final id="done"/>
				</scxml>
				""") { SessionId = sessionId }, SecurityContext.Standard);

		await scopeManager.Destroy(sessionId);

		// The result is the destroy of the machine, not the failure of the disposal of its scope.
		await Assert.ThrowsAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		Assert.IsTrue(
			provider.Records.Any(static record => record.EventId == EventsDiscardedEventId && record.Message!.Contains(value: "Count: [1]", StringComparison.Ordinal)),
			message: "The dropped event is not recorded.");
		Assert.IsFalse(provider.Records.Any(static record => record.Level == Level.Error));
	}

	/// <summary>
	///     The disposal of the host cancels a machine that still runs: nobody waits for that end, so the task monitor
	///     records it, and it is not a failure.
	/// </summary>
	[TestMethod]
	public async Task HostDisposedWhileAMachineRuns_DisposesWithoutAFailure()
	{
		var provider = new RecordingLogProvider();
		var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(provider));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = SessionId.FromString("cut-off-session") }, SecurityContext.Standard);

		await container.DisposeAsync();

		// The machine ends on its own, after the disposal.
		await provider.Written.WaitFor(() => provider.Records.Any(IsEndOfTheRun) && provider.Records.Any(IsEndOfTheMachine), () => "the end of the machine");

		Assert.IsFalse(provider.Records.Any(static record => record.Level == Level.Error));
		Assert.Contains(substring: "cancelled", provider.Records.Single(IsEndOfTheMachine).Message!);

		return;

		static bool IsEndOfTheRun(Record record) => record.Source == typeof(TaskMonitor.Services.TaskMonitor) && record.Message!.Contains(value: "ExecuteAsync", StringComparison.Ordinal);

		static bool IsEndOfTheMachine(Record record) => record.Source == typeof(StateMachineScopeManager) && record.Message!.StartsWith(value: "State machine ended", StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task HostDisposedWhileAMachineRuns_EndsTheMachine()
	{
		var container = Container.Create<StateMachineProcessorModule>();
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = SessionId.FromString("left-behind-session") }, SecurityContext.Standard);

		await container.DisposeAsync();

		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var end = result.GetResult().AsTask();

		try
		{
			await end.WaitAsync(timeout.Token);
		}
		catch (Exception)
		{
			// How it ends does not matter here, only that it does.
		}

		Assert.IsTrue(end.IsCompleted, message: "The state machine still runs after its host was disposed.");
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task DestroyingOneSession_LeavesTheOtherAbleToReceiveItsCompletionEvent()
	{
		var provider = new RecordingLogProvider();
		var first = SessionId.FromString("first-session");
		var second = SessionId.FromString("second-session");
		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(provider));
		var manager = await container.GetRequiredService<IStateMachineScopeManager>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var stopped = await manager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = first }, SecurityContext.Standard);
		var running = await manager.Start(new ScxmlStringStateMachine(Waiting) { SessionId = second }, SecurityContext.Standard);

		await manager.Destroy(first);
		await Assert.ThrowsAsync<StateMachineDestroyedException>(async () => await stopped.GetResult());
		Assert.IsFalse(running.GetResult().IsCompleted);

		await dispatcher.Dispatch(second, new IncomingEvent { Name = EventName.FromString("go"), Type = EventType.External }, CancellationToken.None);
		await running.GetResult();
		await manager.Destroy(second);

		var endings = provider.Records.Where(static record => record.Source == typeof(StateMachineScopeManager) &&
															  record.Message!.StartsWith(value: "State machine ended", StringComparison.Ordinal))
							  .ToArray();

		Assert.HasCount(expected: 2, endings);
		Assert.Contains(substring: "first-session", endings[0].Message!);
		Assert.Contains(substring: "destroyed", endings[0].Message!);
		Assert.Contains(substring: "second-session", endings[1].Message!);
		Assert.Contains(substring: "completed", endings[1].Message!);
		Assert.IsFalse(provider.Records.Any(static record => record.Level == Level.Error));
	}

	private static async Task<Record[]> Run(string scxml, SessionId sessionId)
	{
		var provider = new RecordingLogProvider();

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(provider));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new ScxmlStringStateMachine(scxml) { SessionId = sessionId }, SecurityContext.Standard);

		return provider.Records.ToArray();
	}

	private sealed record Record(
		Type Source,
		Level Level,
		int EventId,
		string? Message);

	private sealed class RecordingLogProvider : ILogProvider
	{
		private readonly ConcurrentQueue<Record> _records = new();

		public IEnumerable<Record> Records => _records;

		public Signal Written { get; } = new();

	#region Interface ILogProvider

		public bool IsEnabled(Type source, Level level) => true;

		public ValueTask Write(Type source,
							   Level level,
							   int eventId,
							   string? message,
							   IEnumerable<LoggingParameter>? parameters = null)
		{
			_records.Enqueue(new Record(source, level, eventId, message));
			Written.Raise();

			return default;
		}

	#endregion
	}
}
