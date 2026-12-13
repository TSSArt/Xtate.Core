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

using Xtate.Class;
using Xtate.Interpreter;
using Xtate.Interpreter.Services;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Interpreter;

[TestClass]
public class InterpreterRecordsTest
{
	private const string UnhandledError = """
										  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
										    <state id="s">
										      <onentry><raise event="error.execution"/><raise event="go"/></onentry>
										      <transition event="go" target="done"/>
										    </state>
										    <final id="done"/>
										  </scxml>
										  """;

	[TestMethod]
	public async Task UnhandledErrorWithDestroyBehaviourIsAnErrorRecordAndDestroysTheMachine()
	{
		var (records, failure) = await Run(UnhandledError, UnhandledErrorBehaviour.DestroyStateMachine);

		var record = records.Single(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11014);

		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(expected: "Error event 'error.execution' is not handled by any transition. Behaviour: [DestroyStateMachine]", record.Message);
		Assert.IsInstanceOfType<StateMachineDestroyedException>(failure);

		var destroyed = records.Single(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11012);

		Assert.AreEqual(Level.Info, destroyed.Level);
		Assert.StartsWith(expectedPrefix: "State machine is destroyed. Reason: [UnhandledError]", destroyed.Message);
	}

	[TestMethod]
	public async Task UnhandledErrorWithIgnoreBehaviourIsAWarningRecordAndTheMachineGoesOn()
	{
		var (records, failure) = await Run(UnhandledError, UnhandledErrorBehaviour.IgnoreError);

		var record = records.Single(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11014);

		Assert.AreEqual(Level.Warning, record.Level);
		Assert.AreEqual(expected: "Error event 'error.execution' is not handled by any transition. Behaviour: [IgnoreError]", record.Message);
		Assert.IsNull(failure);
	}

	[TestMethod]
	public async Task UnhandledErrorWithTerminateBehaviourIsAnErrorRecordAndFailsTheMachine()
	{
		var (records, failure) = await Run(UnhandledError, UnhandledErrorBehaviour.TerminateStateMachine);

		var record = records.Single(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11014);

		Assert.AreEqual(Level.Error, record.Level);
		Assert.AreEqual(expected: "Error event 'error.execution' is not handled by any transition. Behaviour: [TerminateStateMachine]", record.Message);
		Assert.IsInstanceOfType<StateMachineUnhandledErrorException>(failure);
	}

	[TestMethod]
	public async Task LiveLockIsAWarningRecordWithTheActiveStates()
	{
		var (records, failure) = await Run(
			scxml: """
				   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
				     <state id="spin">
				       <onentry><raise event="e"/><raise event="e"/></onentry>
				       <transition event="e" target="spin"/>
				     </state>
				   </scxml>
				   """,
			behaviour: null);

		var record = records.Single(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11013);

		Assert.AreEqual(Level.Warning, record.Level);
		Assert.StartsWith(expectedPrefix: "Live lock detected, state machine is destroyed. ActiveStates: [spin]", record.Message);
		Assert.IsInstanceOfType<StateMachineDestroyedException>(failure);
		Assert.AreEqual(DestroyReason.LiveLock, ((StateMachineDestroyedException)failure!).Reason);

		// The live lock has its own record, and the destroy record is not written a second time for the same fault.
		Assert.IsFalse(records.Any(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11012));
	}

	[TestMethod]
	public async Task ExternalEventsThatNobodyReadAreRecordedAtTheEnd()
	{
		var (records, failure) = await Run(
			scxml: """
				   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
				     <state id="s">
				       <onentry><send event="first"/><send event="second"/><send event="third"/></onentry>
				       <transition event="first" target="done"/>
				     </state>
				     <final id="done"/>
				   </scxml>
				   """,
			behaviour: null);

		var record = records.Single(static r => r.Source == typeof(StateMachineInterpreter) && r.EventId == 11018);

		Assert.AreEqual(Level.Debug, record.Level);
		Assert.AreEqual(expected: "External events left in the queue are dropped. Count: [2]", record.Message);
		Assert.IsNull(failure);
	}

	private static async Task<(Record[] Records, Exception? Failure)> Run(string scxml, UnhandledErrorBehaviour? behaviour)
	{
		var provider = new RecordingLogProvider();

		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(provider);

																					  if (behaviour is { } value)
																					  {
																						  services.AddConstant<IUnhandledErrorBehaviour>(new FixedBehaviour(value));
																					  }
																				  });

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		Exception? failure = null;

		try
		{
			await scopeManager.Execute(new ScxmlStringStateMachine(scxml), SecurityContext.Standard);
		}
		catch (Exception ex)
		{
			failure = ex;
		}

		return (provider.Records.ToArray(), failure);
	}

	private sealed record Record(
		Type Source,
		Level Level,
		int EventId,
		string? Message);

	private sealed class FixedBehaviour(UnhandledErrorBehaviour behaviour) : IUnhandledErrorBehaviour
	{
	#region Interface IUnhandledErrorBehaviour

		public UnhandledErrorBehaviour Behaviour => behaviour;

	#endregion
	}

	private sealed class RecordingLogProvider : ILogProvider
	{
		private readonly ConcurrentQueue<Record> _records = new();

		public IEnumerable<Record> Records => _records;

	#region Interface ILogProvider

		public bool IsEnabled(Type source, Level level) => true;

		public ValueTask Write(Type source,
							   Level level,
							   int eventId,
							   string? message,
							   IEnumerable<LoggingParameter>? parameters = null)
		{
			_records.Enqueue(new Record(source, level, eventId, message));

			return default;
		}

	#endregion
	}
}
