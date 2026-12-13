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

using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Logging.Services;

namespace Xtate.Core.Test.UnitTests;

/// <summary>Collects what is written to the log, for the tests that look at the records themselves: level, id and text.</summary>
internal sealed class RecordingLog : ILogProvider
{
	private readonly ConcurrentQueue<Entry> _entries = new();

	public Entry[] Entries => _entries.ToArray();

	/// <summary>Runs when a record is written and holds the writer until it is done: for a test that must act at that moment.</summary>
	public Func<Entry, ValueTask>? OnWrite { get; set; }

#region Interface ILogProvider

	public bool IsEnabled(Type source, Level level) => true;

	public ValueTask Write(Type source,
						   Level level,
						   int eventId,
						   string? message,
						   IEnumerable<LoggingParameter>? parameters = null)
	{
		var entry = new Entry(source, level, eventId, message, parameters?.ToArray() ?? []);
		_entries.Enqueue(entry);

		return OnWrite?.Invoke(entry) ?? default;
	}

#endregion

	public Entry Single(int eventId) => Entries.Single(entry => entry.EventId == eventId);

	public bool Has(int eventId) => Entries.Any(entry => entry.EventId == eventId);

	/// <summary>A logger that writes to this log: for the classes that a test makes with <c>new</c>.</summary>
	public ILogger<TSource> CreateLogger<TSource>() =>
		new Logger<TSource>
		{
			LogWriters = [],
			NonGenericLogWriters = [this],
			LogEnrichers = Items<ILogEnricher<TSource>>(),
			EntityParserHandlers = Items<IEntityParserHandler>(new ExceptionTypeParser())
		};

	private static async IAsyncEnumerable<T> Items<T>(params T[] items)
	{
		await Task.CompletedTask;

		foreach (var item in items)
		{
			yield return item;
		}
	}

	internal sealed record Entry(
		Type Source,
		Level Level,
		int EventId,
		string? Message,
		LoggingParameter[] Parameters)
	{
		/// <summary>The type of the exception that came with the record, or <see langword="null" />.</summary>
		public string? ExceptionType =>
			Parameters.Where(static parameter => parameter.Name == ExceptionTypeParser.ParameterName).Select(static parameter => parameter.Value as string).FirstOrDefault();
	}

	private sealed class ExceptionTypeParser : IEntityParserHandler
	{
		public const string ParameterName = "exceptionType";

	#region Interface IEntityParserHandler

		public IEnumerable<LoggingParameter>? EnumerateProperties<T>(T entity) => entity is Exception exception ? [new LoggingParameter(ParameterName, exception.GetType().Name)] : null;

		public Level Level => Level.Error;

	#endregion
	}
}
