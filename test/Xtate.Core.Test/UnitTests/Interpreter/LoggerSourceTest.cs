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

using System.Collections.Concurrent;
using Xtate.Class;
using Xtate.Interpreter.Services;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Interpreter;

[TestClass]
public class LoggerSourceTest
{
	[TestMethod]
	[Ignore("LogController: declares ILogger<ILogController>, so the record of <log> has the interface as its source instead of the declaring class LogController.")]
	public async Task LogElementRecordHasLogControllerAsSource()
	{
		var records = await Run("""
								<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								  <final id="done"><onentry><log label="marker-text"/></onentry></final>
								</scxml>
								""");

		var record = records.Single(static r => r.Message == "marker-text");

		Assert.AreEqual(typeof(LogController), record.Source);
	}

	[TestMethod]
	[Ignore("InvokeController: declares ILogger<IInvokeController>, so the 'Start invoke' record has the interface as its source instead of the declaring class InvokeController.")]
	public async Task StartInvokeRecordHasInvokeControllerAsSource()
	{
		var records = await Run("""
								<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								  <state id="parent">
								    <invoke type="scxml">
								      <content>
								        <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0"><final id="child"/></scxml>
								      </content>
								    </invoke>
								    <transition event="done.invoke" target="done"/>
								  </state>
								  <final id="done"/>
								</scxml>
								""");

		var record = records.First(static r => r.Message?.StartsWith("Start invoke", StringComparison.Ordinal) == true);

		Assert.AreEqual(typeof(InvokeController), record.Source);
	}

	[TestMethod]
	[DataRow("", Level.Info)]
	[DataRow("level='Info'", Level.Info)]
	[DataRow("level='Warning'", Level.Warning)]
	[DataRow("level='Error'", Level.Error)]
	[DataRow("level='Debug'", Level.Debug)]
	[DataRow("level='Trace'", Level.Trace)]
	[DataRow("level='Verbose'", Level.Verbose)]
	public async Task LogElementRecordHasLevelOfElement(string attribute, Level expected)
	{
		var records = await Run($"""
								 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
								   <final id="done"><onentry><log {attribute} label="marker-text"/></onentry></final>
								 </scxml>
								 """);

		var record = records.Single(static r => r.Message == "marker-text");

		Assert.AreEqual(expected, record.Level);
	}

	private static async Task<Record[]> Run(string scxml)
	{
		var provider = new RecordingLogProvider();

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(provider));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new ScxmlStringStateMachine(scxml), SecurityContext.Standard);

		return provider.Records.ToArray();
	}

	private sealed record Record(Type Source, Level Level, int EventId, string? Message);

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
