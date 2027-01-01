// Copyright © 2019-2027 Sergii Artemenko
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

using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Persistence;

namespace Xtate.Core.Test.UnitTests.Application;

[TestClass]
public class XtateApplicationLoggingTest
{
	[TestMethod]
	public async Task StartWritesTheConfigurationAsInfo()
	{
		var records = await Start(static _ => { });

		var record = records.Single(static r => r.EventId == 14801);

		Assert.AreEqual(Level.Info, record.Level);
		Assert.StartsWith(expectedPrefix: "Xtate application is configured. PersistenceLevel: [None]", record.Message);
		Assert.HasCount(expected: 1, records.Where(static r => r.Level == Level.Info));
		Assert.IsFalse(records.Any(static r => r.Level >= Level.Warning));
	}

	[TestMethod]
	public async Task PersistenceWithoutDirectoryIsAWarning()
	{
		var records = await Start(static options => options.PersistenceLevel = PersistenceLevel.StableState);

		var record = records.Single(static r => r.EventId == 14802);

		Assert.AreEqual(Level.Warning, record.Level);
		Assert.StartsWith(expectedPrefix: "Persistence is on without PersistenceDirectory", record.Message);
	}

	[TestMethod]
	public async Task AllowedXIncludeIsAWarningWithTheNestingLimit()
	{
		var records = await Start(static options => options.XIncludeAllowed = true);

		var record = records.Single(static r => r.EventId == 14803);

		Assert.AreEqual(Level.Warning, record.Level);
		Assert.StartsWith(expectedPrefix: "XInclude is allowed", record.Message);
	}

	[TestMethod]
	public async Task IgnoredUnhandledErrorsAreAWarning()
	{
		var records = await Start(static options => options.UnhandledErrorBehaviour = UnhandledErrorBehaviour.IgnoreError);

		var record = records.Single(static r => r.EventId == 14804);

		Assert.AreEqual(Level.Warning, record.Level);
		Assert.StartsWith(expectedPrefix: "Unhandled errors are ignored", record.Message);
	}

	private static async Task<Record[]> Start(Action<XtateApplicationOptions> configure)
	{
		var provider = new RecordingLogProvider();

		await using var application = await XtateApplication.CreateBuilder()
															.AddServices(services => services.AddConstant<ILogProvider>(provider))
															.Configure(configure)
															.Start();
		await application.Stop();

		return provider.Records.Where(static r => r.Source == typeof(XtateApplicationBuilder)).ToArray();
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
