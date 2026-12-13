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
using System.Text;
using Xtate.Logging.Provider;

namespace Xtate.Logging.Services;

[InstantiatedByIoC]
public class TraceLogProvider<TSource>(IEnumerable<TraceListener> traceListeners) : TraceLogProvider(typeof(TSource).FullName!, traceListeners), ILogProvider<TSource>;

public abstract class TraceLogProvider
{
	private static readonly string[] Formats = new string[16];

	private readonly TraceSource _traceSource;

	protected TraceLogProvider(string name, IEnumerable<TraceListener> traceListeners)
	{
		_traceSource = new TraceSource(name, SourceLevels.Information);

		foreach (var traceListener in traceListeners)
		{
			_traceSource.Listeners.Add(traceListener);
		}
	}

	/// <summary>
	///     What is written; by default <see cref="System.Diagnostics.SourceLevels.Information" /> and above. Only
	///     <see cref="System.Diagnostics.SourceLevels.All" /> adds <see cref="Level.Verbose" />, which contains event data and
	///     parameters of invokes.
	/// </summary>
	public SourceLevels Levels { init => _traceSource.Switch.Level = value; }

	public virtual bool IsEnabled(Level level) =>
		level == Level.Verbose ? _traceSource.Switch.Level == SourceLevels.All : _traceSource.Switch.ShouldTrace(GetTraceEventType(level));

	private static string GetFormat(int len) => len < Formats.Length ? Formats[len] ??= FormatFactory(len) : FormatFactory(len);

	private static string FormatFactory(int argsCount)
	{
		var sb = new StringBuilder(argsCount * 10);

		sb.Append(@"{0}");

		for (var i = 1; i < argsCount; i++)
		{
			sb.AppendLine().Append(@"  {").Append(i).Append('}');
		}

		return sb.ToString();
	}

	private static TraceEventType GetTraceEventType(Level level) =>
		level switch
		{
			Level.Error   => TraceEventType.Error,
			Level.Warning => TraceEventType.Warning,
			Level.Info    => TraceEventType.Information,
			Level.Debug   => TraceEventType.Verbose,
			Level.Trace   => TraceEventType.Verbose,
			Level.Verbose => TraceEventType.Verbose,
			_             => throw Infra.Unmatched(level)
		};

	public ValueTask Write(Level level,
						   int eventId,
						   string? message,
						   IEnumerable<LoggingParameter>? parameters)
	{
		if (IsEnabled(level))
		{
			var args = new List<LoggingParameter> { new(string.Empty, message ?? string.Empty) };

			if (parameters is not null)
			{
				args.AddRange(parameters);
			}

			_traceSource.TraceEvent(GetTraceEventType(level), eventId, GetFormat(args.Count), [.. args]);
		}

		return default;
	}
}
