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

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Logging.Internal;
using Xtate.Logging.Provider;
using Xtate.Logging.Services;

namespace Xtate.Core.Test.UnitTests.Common;

[TestClass]
public class LoggerCoverageTest
{
	[TestMethod]
	public async Task NonGenericProviderReceivesInterpolatedMessageParameters()
	{
		var provider = new CapturingNonGenericProvider(Level.Info);
		var logger = CreateLogger(Mock.Of<ILogProvider<TestSource>>(), provider);
		const int number = 42;
		await logger.Write(Level.Info, eventId: 71, $"Number={number:D3}");
		var entry = provider.Entries.Single();
		Assert.AreEqual(expected: "Number=042", entry.Message);
		Assert.AreEqual(typeof(TestSource), entry.Source);
		Assert.AreEqual(nameof(number), entry.Parameters.Single().Name);
		Assert.AreEqual(expected: 42, entry.Parameters.Single().Value);
		Assert.AreEqual(expected: "D3", entry.Parameters.Single().Format);
	}

	[TestMethod]
	[DataRow("is-enabled")]
	[DataRow("call")]
	[DataRow("task")]
	public async Task FailingProviderNeitherReachesTheCallerNorSilencesTheOthers(string failsAt)
	{
		var failure = new InvalidOperationException("the log fails");
		var failing = new Mock<ILogProvider>();
		var enabled = failing.Setup(p => p.IsEnabled(It.IsAny<Type>(), It.IsAny<Level>()));
		var write = failing.Setup(p => p.Write(It.IsAny<Type>(), It.IsAny<Level>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<IEnumerable<LoggingParameter>?>()));

		switch (failsAt)
		{
			case "is-enabled": enabled.Throws(failure); break;
			case "call":
				enabled.Returns(true);
				write.Throws(failure);

				break;
			case "task":
				enabled.Returns(true);
				write.Returns(ValueTask.FromException(failure));

				break;
		}

		var working = new RecordingLog();
		var logger = new Logger<TestSource>
					 {
						 LogWriters = [], NonGenericLogWriters = [failing.Object, working], LogEnrichers = Items<ILogEnricher<TestSource>>(), EntityParserHandlers = Items<IEntityParserHandler>()
					 };

		await logger.Write(Level.Error, eventId: 1, $"interpolated {failsAt}");
		await logger.Write(Level.Error, eventId: 2, message: "plain", failure);

		Assert.AreEqual($"interpolated {failsAt}", working.Single(1).Message);
		Assert.AreEqual(expected: "plain", working.Single(2).Message);
	}

	[TestMethod]
	public async Task RecordIsWrittenWithItsExceptionWhenTheEnrichersCannotBeMade()
	{
		var log = new RecordingLog();
		var failure = new InvalidOperationException("execution failed");
		var logger = new Logger<TestSource> { LogWriters = [], NonGenericLogWriters = [log], LogEnrichers = Items<ILogEnricher<TestSource>>(), EntityParserHandlers = FailingParsers() };

		await logger.Write(Level.Error, eventId: 1, message: "plain", failure);

		Assert.AreSame(failure, log.Single(1).Parameters.Single(static parameter => parameter.Name == "Exception").Value);
	}

	/// <summary>
	///     An enricher may read what the state machine changes on another thread: the record is worth more than the
	///     enrichment.
	/// </summary>
	[TestMethod]
	public async Task FailingEnricherAndParserCostOnlyTheirOwnProperties()
	{
		var failure = new InvalidOperationException("execution failed");
		var brokenEnricher = new Mock<ILogEnricher<TestSource>>();
		brokenEnricher.Setup(static e => e.EnumerateProperties()).Returns(OneThenFails());
		var enricher = Mock.Of<ILogEnricher<TestSource>>(e => e.Namespace == "ok" && e.EnumerateProperties() == new[] { new LoggingParameter("session", "s1") });
		var brokenParser = new Mock<IEntityParserHandler>();
		brokenParser.Setup(static h => h.EnumerateProperties(It.IsAny<Exception>())).Throws(new InvalidOperationException("the parser fails"));
		var parser = Mock.Of<IEntityParserHandler>(h => h.EnumerateProperties(failure) == new[] { new LoggingParameter("Exception", failure) });
		var log = new RecordingLog();
		var logger = new Logger<TestSource>
					 {
						 LogWriters = [], NonGenericLogWriters = [log], LogEnrichers = Items(brokenEnricher.Object, enricher), EntityParserHandlers = Items(brokenParser.Object, parser)
					 };

		await logger.Write(Level.Error, eventId: 1, message: "text", failure);

		CollectionAssert.AreEqual(new[] { "Exception", "first", "session" }, log.Single(1).Parameters.Select(static parameter => parameter.Name).ToArray());

		static IEnumerable<LoggingParameter> OneThenFails()
		{
			yield return new LoggingParameter(name: "first", value: 1);

			throw new InvalidOperationException("Collection was modified");
		}
	}

	private static async IAsyncEnumerable<T> Items<T>(params T[] items)
	{
		await Task.CompletedTask;

		foreach (var item in items)
		{
			yield return item;
		}
	}

	private static async IAsyncEnumerable<IEntityParserHandler> FailingParsers()
	{
		await Task.CompletedTask;

		throw new InvalidOperationException("the parsers cannot be made");
#pragma warning disable CS0162 // Makes the method an iterator
		yield break;
#pragma warning restore CS0162
	}

	[TestMethod]
	public void IsEnabledChecksGenericThenNonGenericProvidersAndExposesInvariantFormat()
	{
		var generic = new Mock<ILogProvider<TestSource>>();
		var nonGeneric = new Mock<ILogProvider>();
		var logger = CreateLogger(generic.Object, nonGeneric.Object);

		generic.Setup(p => p.IsEnabled(Level.Warning)).Returns(true);
		Assert.IsTrue(logger.IsEnabled(Level.Warning));
		nonGeneric.Verify(p => p.IsEnabled(typeof(TestSource), Level.Warning), Times.Never);

		generic.Setup(p => p.IsEnabled(Level.Info)).Returns(false);
		nonGeneric.Setup(p => p.IsEnabled(typeof(TestSource), Level.Info)).Returns(true);
		Assert.IsTrue(logger.IsEnabled(Level.Info));

		generic.Setup(p => p.IsEnabled(Level.Debug)).Returns(false);
		nonGeneric.Setup(p => p.IsEnabled(typeof(TestSource), Level.Debug)).Returns(false);
		Assert.IsFalse(logger.IsEnabled(Level.Debug));
		Assert.AreSame(CultureInfo.InvariantCulture, logger.FormatProvider);
	}

	[TestMethod]
	public async Task TraceLogProviderMapsLevelsAndFormatsNullShortAndLongParameterLists()
	{
		var listener = new CapturingTraceListener();
		var provider = new TraceLogProvider<TestSource>([listener]);

		Assert.IsTrue(provider.IsEnabled(Level.Error));
		Assert.IsTrue(provider.IsEnabled(Level.Warning));
		Assert.IsTrue(provider.IsEnabled(Level.Info));
		Assert.IsFalse(provider.IsEnabled(Level.Debug));
		Assert.IsFalse(provider.IsEnabled(Level.Trace));
		Assert.IsFalse(provider.IsEnabled(Level.Verbose));

		await provider.Write(Level.Info, eventId: 10, message: null, parameters: null);
		await provider.Write(Level.Warning, eventId: 11, message: "short", [new LoggingParameter(name: "name", value: "value")]);
		var longParameters = Enumerable.Range(start: 0, count: 17).Select(static i => new LoggingParameter($"p{i}", i));
		await provider.Write(Level.Error, eventId: 12, message: "long", longParameters);

		StringAssert.Contains(listener.Output, substring: "short");
		StringAssert.Contains(listener.Output, substring: "value");
		StringAssert.Contains(listener.Output, substring: "long");
		StringAssert.Contains(listener.Output, substring: "p16");
		Assert.ThrowsExactly<InvalidOperationException>(() => provider.IsEnabled((Level)int.MaxValue));
	}

	[TestMethod]
	public void TraceLogProviderWritesVerboseOnlyWhenAllIsAskedFor()
	{
		var debug = new TraceLogProvider<TestSource>([]) { Levels = SourceLevels.Verbose };

		Assert.IsTrue(debug.IsEnabled(Level.Debug));
		Assert.IsTrue(debug.IsEnabled(Level.Trace));
		Assert.IsFalse(debug.IsEnabled(Level.Verbose));

		var all = new TraceLogProvider<TestSource>([]) { Levels = SourceLevels.All };

		Assert.IsTrue(all.IsEnabled(Level.Verbose));
	}

	[TestMethod]
	[DataRow("https://user:secret@host.example:8443/a%20b/c?token=1#part", "https://host.example:8443/a%20b/c#part")]
	[DataRow("urn:example:thing", "urn:example:thing")]
	[DataRow("machine.scxml?key=1", "machine.scxml")]
	[DataRow("machine.scxml?key=1#part?", "machine.scxml#part?")]
	[DataRow("#_internal", "#_internal")]
	[DataRow("mailto:someone@example.com", "mailto:example.com")]
	public void UriIsLoggedWithoutCredentialsAndQuery(string uri, string expected) => Assert.AreEqual(expected, new Uri(uri, UriKind.RelativeOrAbsolute).ToLogString());

	[TestMethod]
	public async Task LoggerWritesToGenericAndNonGenericProvidersWithEntityParserAndEnrichers()
	{
		var generic = new CapturingGenericProvider(Level.Info, Level.Debug, Level.Warning);
		var nonGeneric = new CapturingNonGenericProvider(Level.Info, Level.Debug, Level.Warning);
		var parser = new Parser(Level.Debug, new LoggingParameter(name: "entity", value: "parsed"));
		var nullParser = new Parser(Level.Debug, parameter: null);
		var disabledParser = new Parser(Level.Trace, new LoggingParameter(name: "disabled", value: true));
		var namedEnricher = new Enricher(Level.Warning, ns: "context", new LoggingParameter(name: "named", value: 7));
		var fallbackEnricher = new Enricher(Level.Warning, ns: null, new LoggingParameter(name: "fallback", value: 8));
		var disabledEnricher = new Enricher(Level.Trace, ns: "disabled", new LoggingParameter(name: "ignored", value: 9));
		var logger = new Logger<TestSource>
					 {
						 LogWriters = [generic],
						 NonGenericLogWriters = [nonGeneric],
						 LogEnrichers = AsAsync<ILogEnricher<TestSource>>(namedEnricher, fallbackEnricher, disabledEnricher),
						 EntityParserHandlers = AsAsync<IEntityParserHandler>(parser, nullParser, disabledParser)
					 };

		await logger.Write(Level.Info, eventId: 21, message: "plain", entity: "payload");
		await logger.Write(Level.Info, eventId: 22, message: "without entity");

		Assert.HasCount(expected: 2, generic.Entries);
		Assert.HasCount(expected: 2, nonGeneric.Entries);
		Assert.AreEqual(Level.Info, generic.Entries[0].Level);
		Assert.AreEqual(expected: "plain", generic.Entries[0].Message);
		Assert.AreEqual(expected: 21, generic.Entries[0].EventId);
		CollectionAssert.AreEqual(
			new[] { "prop::entity", "context::named", $"{nameof(Enricher)}::fallback" },
			generic.Entries[0].Parameters.Select(static parameter => parameter.FullName()).ToArray());
		CollectionAssert.AreEqual(
			new[] { "context::named", $"{nameof(Enricher)}::fallback" },
			generic.Entries[1].Parameters.Select(static parameter => parameter.FullName()).ToArray());
		CollectionAssert.AreEqual(
			generic.Entries[0].Parameters.Select(static parameter => parameter.FullName()).ToArray(),
			nonGeneric.Entries[0].Parameters.Select(static parameter => parameter.FullName()).ToArray());
		Assert.AreEqual(typeof(TestSource), nonGeneric.Entries[0].Source);
		Assert.AreEqual(Level.Info, nonGeneric.Entries[0].Level);
		Assert.AreEqual(expected: 21, nonGeneric.Entries[0].EventId);
		Assert.AreEqual(expected: "plain", nonGeneric.Entries[0].Message);
		Assert.AreEqual(expected: 2, parser.Calls);
		Assert.AreEqual(expected: 2, nullParser.Calls);
		Assert.AreEqual(expected: 0, disabledParser.Calls);
		Assert.AreEqual(expected: 4, namedEnricher.Calls);
		Assert.AreEqual(expected: 4, fallbackEnricher.Calls);
		Assert.AreEqual(expected: 0, disabledEnricher.Calls);
	}

	[TestMethod]
	public async Task LoggerInterpolatedWritesCaptureFormatsExpressionsAlignmentAndDisabledShortCircuit()
	{
		var generic = new CapturingGenericProvider(Level.Info);
		var logger = new Logger<TestSource>
					 {
						 LogWriters = [generic],
						 NonGenericLogWriters = [],
						 LogEnrichers = EmptyAsync<ILogEnricher<TestSource>>(),
						 EntityParserHandlers = EmptyAsync<IEntityParserHandler>()
					 };
		const int number = 42;
		var formattable = new FormattableValue("formattable");
		var plain = new PlainValue("plain");

		await logger.Write(Level.Info, eventId: 31, $"N={number,5:D3}; F={formattable,-15:U}; P={plain}");
		await logger.Write(Level.Info, eventId: 32, message: "literal only");

		Assert.HasCount(expected: 2, generic.Entries);
		Assert.AreEqual(expected: "N=  042; F=FORMATTABLE    ; P=plain", generic.Entries[0].Message);
		Assert.HasCount(expected: 3, generic.Entries[0].Parameters);
		Assert.AreEqual(nameof(number), generic.Entries[0].Parameters[0].Name);
		Assert.AreEqual(expected: "D3", generic.Entries[0].Parameters[0].Format);
		Assert.AreSame(formattable, generic.Entries[0].Parameters[1].Value);
		Assert.AreEqual(expected: "U", generic.Entries[0].Parameters[1].Format);
		Assert.AreSame(plain, generic.Entries[0].Parameters[2].Value);
		Assert.AreEqual(expected: "literal only", generic.Entries[1].Message);
		Assert.IsEmpty(generic.Entries[1].Parameters);

		var disabledLogger = new ToggleLogger(enabled: false);
		var disabledHandler = new LoggingInterpolatedStringHandler(literalLength: 4, formattedCount: 1, disabledLogger, Level.Trace, out var shouldFormat);
		Assert.IsFalse(shouldFormat);
		Assert.IsNull(disabledHandler.ToString(out var disabledParameters));
		Assert.IsTrue(disabledParameters.IsDefault);
	}

	[TestMethod]
	public async Task LoggerInterpolatedWritesHonorExplicitParameterNamesInFormatClause()
	{
		var generic = new CapturingGenericProvider(Level.Info);
		var logger = new Logger<TestSource>
					 {
						 LogWriters = [generic],
						 NonGenericLogWriters = [],
						 LogEnrichers = EmptyAsync<ILogEnricher<TestSource>>(),
						 EntityParserHandlers = EmptyAsync<IEntityParserHandler>()
					 };
		var method = new KeyValuePair<string, string>(key: "k", value: "POST");
		const double elapsedMs = 12.3456;
		const int count = 7;

		await logger.Write(Level.Info, eventId: 33, $"HTTP {method.Value:@method} in {elapsedMs:@elapsedMs|F2} ms; {count,5:@cnt|D3}; {count:@|D2}; {count:@n|}");

		var entry = generic.Entries.Single();
		Assert.AreEqual(expected: "HTTP POST in 12.35 ms;   007; 07; 7", entry.Message);
		Assert.HasCount(expected: 5, entry.Parameters);

		Assert.AreEqual(expected: "method", entry.Parameters[0].Name);
		Assert.AreEqual(expected: "POST", entry.Parameters[0].Value);
		Assert.IsNull(entry.Parameters[0].Format);

		Assert.AreEqual(expected: "elapsedMs", entry.Parameters[1].Name);
		Assert.AreEqual(expected: "F2", entry.Parameters[1].Format);

		Assert.AreEqual(expected: "cnt", entry.Parameters[2].Name);
		Assert.AreEqual(expected: "D3", entry.Parameters[2].Format);

		Assert.AreEqual(nameof(count), entry.Parameters[3].Name);
		Assert.AreEqual(expected: "D2", entry.Parameters[3].Format);

		Assert.AreEqual(expected: "n", entry.Parameters[4].Name);
		Assert.IsNull(entry.Parameters[4].Format);
	}

	/// <summary>
	///     A service shared by the container keeps the logger of the scope that asked for it first, which may be gone at
	///     the first record.
	/// </summary>
	[TestMethod]
	public async Task RecordIsWrittenWithItsExceptionWhenTheScopeOfTheLoggerIsGone()
	{
		var provider = new CapturingNonGenericProvider(Level.Info);
		var logger = new Logger<TestSource>
					 {
						 LogWriters = [],
						 NonGenericLogWriters = [provider],
						 LogEnrichers = Gone<ILogEnricher<TestSource>>(),
						 EntityParserHandlers = Gone<IEntityParserHandler>()
					 };
		var exception = new InvalidOperationException();

		await logger.Write(Level.Info, eventId: 72, message: "first", exception);
		await logger.Write(Level.Info, eventId: 73, message: "second");

		CollectionAssert.AreEqual(new[] { "first", "second" }, provider.Entries.Select(entry => entry.Message).ToArray());
		Assert.AreSame(exception, provider.Entries[0].Parameters.Single(parameter => parameter.Name == "Exception").Value);
	}

	private static async IAsyncEnumerable<T> Gone<T>()
	{
		await Task.Yield();

		ThrowGone();

		yield break;

		static void ThrowGone() => throw new ObjectDisposedException(objectName: "scope");
	}

	private static Logger<TestSource> CreateLogger(ILogProvider<TestSource> generic, ILogProvider nonGeneric) =>
		new()
		{
			LogWriters = [generic],
			NonGenericLogWriters = [nonGeneric],
			LogEnrichers = EmptyAsync<ILogEnricher<TestSource>>(),
			EntityParserHandlers = EmptyAsync<IEntityParserHandler>()
		};

	private static async IAsyncEnumerable<T> EmptyAsync<T>()
	{
		await Task.Yield();

		yield break;
	}

	private static async IAsyncEnumerable<T> AsAsync<T>(params T[] items)
	{
		await Task.Yield();

		foreach (var item in items)
		{
			yield return item;
		}
	}

	private sealed class CapturingTraceListener : TraceListener
	{
		private readonly StringBuilder _output = new();

		public string Output => _output.ToString();

		public override void Write(string? message) => _output.Append(message);

		public override void WriteLine(string? message) => _output.AppendLine(message);
	}

	// Moq must be able to proxy ILogProvider<TestSource> at runtime.
	// ReSharper disable once MemberCanBePrivate.Global
	public sealed class TestSource;

	private sealed class CapturingGenericProvider(params Level[] enabledLevels) : ILogProvider<TestSource>
	{
		private readonly HashSet<Level> _enabledLevels = [.. enabledLevels];

		public List<GenericEntry> Entries { get; } = [];

	#region Interface ILogProvider<TestSource>

		public bool IsEnabled(Level level) => _enabledLevels.Contains(level);

		public ValueTask Write(Level level,
							   int eventId,
							   string? message,
							   IEnumerable<LoggingParameter>? parameters = null)
		{
			Entries.Add(new GenericEntry(level, eventId, message, parameters?.ToArray() ?? []));

			return ValueTask.CompletedTask;
		}

	#endregion
	}

	private sealed class CapturingNonGenericProvider(params Level[] enabledLevels) : ILogProvider
	{
		private readonly HashSet<Level> _enabledLevels = [.. enabledLevels];

		public List<NonGenericEntry> Entries { get; } = [];

	#region Interface ILogProvider

		public bool IsEnabled(Type source, Level level) => _enabledLevels.Contains(level);

		public ValueTask Write(Type source,
							   Level level,
							   int eventId,
							   string? message,
							   IEnumerable<LoggingParameter>? parameters = null)
		{
			Entries.Add(new NonGenericEntry(source, level, eventId, message, parameters?.ToArray() ?? []));

			return ValueTask.CompletedTask;
		}

	#endregion
	}

	private sealed class Parser(Level level, LoggingParameter? parameter) : IEntityParserHandler
	{
		public int Calls { get; private set; }

	#region Interface IEntityParserHandler

		public IEnumerable<LoggingParameter>? EnumerateProperties<T>(T entity)
		{
			Calls++;

			return parameter is { } value ? [value] : null;
		}

		public Level Level { get; } = level;

	#endregion
	}

	private sealed class Enricher(Level level, string? ns, LoggingParameter parameter) : ILogEnricher<TestSource>
	{
		public int Calls { get; private set; }

	#region Interface ILogEnricher<TestSource>

		public IEnumerable<LoggingParameter> EnumerateProperties()
		{
			Calls++;

			return [parameter];
		}

		public string? Namespace { get; } = ns;

		public Level Level { get; } = level;

	#endregion
	}

	private sealed class ToggleLogger(bool enabled) : ILogger
	{
	#region Interface ILogger

		public bool IsEnabled(Level level) => enabled;

		public IFormatProvider FormatProvider => CultureInfo.InvariantCulture;

	#endregion
	}

	private sealed class FormattableValue(string value) : IFormattable
	{
	#region Interface IFormattable

		public string ToString(string? format, IFormatProvider? formatProvider) => format == "U" ? value.ToUpperInvariant() : value;

	#endregion
	}

	private sealed class PlainValue(string value)
	{
		public override string ToString() => value;
	}

	private sealed record GenericEntry(
		Level Level,
		int EventId,
		string? Message,
		LoggingParameter[] Parameters);

	private sealed record NonGenericEntry(
		Type Source,
		Level Level,
		int EventId,
		string? Message,
		LoggingParameter[] Parameters);
}
