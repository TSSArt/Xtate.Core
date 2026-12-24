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
using Xtate.Logging.Internal;
using Xtate.Logging.Provider;

namespace Xtate.Logging.Services;

/// <summary>
///     Writes a record to every log provider. A provider, an enricher or a parser that fails costs its own part of the
///     record:
///     the other providers still get theirs, and the caller never sees the failure (<see cref="ILogger{TSource}" />).
/// </summary>
[InstantiatedByIoC]
public class Logger<TSource> : ILogger<TSource>
{
	private static readonly ImmutableArray<IEntityParserHandler> ExceptionOnly = [new ExceptionHandler()];

	[SuppressMessage(category: "ReSharper", checkId: "StaticMemberInGenericType")]
	private static int _failureReported;

	private ImmutableArray<IEntityParserHandler> _entityParserHandlers;

	private ImmutableArray<ILogEnricher<TSource>> _logEnrichers;

	public required IReadOnlyCollection<ILogProvider> NonGenericLogWriters { private get; [SetByIoC] init; }

	public required IReadOnlyCollection<ILogProvider<TSource>> LogWriters { private get; [SetByIoC] init; }

	public required IAsyncEnumerable<ILogEnricher<TSource>> LogEnrichers { private get; [SetByIoC] init; }

	public required IAsyncEnumerable<IEntityParserHandler> EntityParserHandlers { private get; [SetByIoC] init; }

#region Interface ILogger

	public virtual bool IsEnabled(Level level)
	{
		foreach (var logWriter in LogWriters)
		{
			if (IsEnabled(logWriter, level))
			{
				return true;
			}
		}

		foreach (var logWriter in NonGenericLogWriters)
		{
			if (IsEnabled(logWriter, level))
			{
				return true;
			}
		}

		return false;
	}

	public virtual IFormatProvider FormatProvider => CultureInfo.InvariantCulture;

#endregion

#region Interface ILogger<TSource>

	public virtual ValueTask Write(Level level, int eventId, string? message) => Write(level, eventId, message, formattedMessage: default, default(Empty));

	public virtual ValueTask Write(Level level, int eventId, [InterpolatedStringHandlerArgument("", "level")] LoggingInterpolatedStringHandler formattedMessage) =>
		Write(level, eventId, message: null, formattedMessage, default(Empty));

	public virtual ValueTask Write<TEntity>(Level level,
											int eventId,
											string? message,
											TEntity entity) =>
		Write(level, eventId, message, formattedMessage: default, entity);

	public virtual ValueTask Write<TEntity>(Level level,
											int eventId,
											[InterpolatedStringHandlerArgument("", "level")]
											LoggingInterpolatedStringHandler formattedMessage,
											TEntity entity) =>
		Write(level, eventId, message: null, formattedMessage, entity);

#endregion

	private static bool IsEnabled(ILogProvider<TSource> logWriter, Level level)
	{
		try
		{
			return logWriter.IsEnabled(level);
		}
		catch (Exception ex)
		{
			ReportFailure(ex);

			return false;
		}
	}

	private static bool IsEnabled(ILogProvider logWriter, Level level)
	{
		try
		{
			return logWriter.IsEnabled(typeof(TSource), level);
		}
		catch (Exception ex)
		{
			ReportFailure(ex);

			return false;
		}
	}

	/// <summary>
	///     The log itself is broken here, so its failure goes to the .NET trace: once, because the next record may fail
	///     the same way.
	/// </summary>
	private static void ReportFailure(Exception exception)
	{
		if (Interlocked.Exchange(ref _failureReported, value: 1) != 0)
		{
			return;
		}

		try
		{
			Trace.TraceError($"Xtate: the log failed, a record is lost. Source: [{typeof(TSource).FullName}], ExceptionType: [{exception.GetType().FullName}]");
		}
		catch (Exception)
		{
			// There is nobody left to tell.
		}
	}

	private ValueTask Write<TEntity>(Level level,
									 int eventId,
									 string? message,
									 LoggingInterpolatedStringHandler formattedMessage,
									 TEntity entity)
	{
		ImmutableArray<LoggingParameter> messageParameters = default;

		if (message is null)
		{
			if (!IsEnabled(level))
			{
				return default;
			}

			message = formattedMessage.ToString(out messageParameters);
		}

		return Write(level, eventId, message, messageParameters, entity);
	}

	private async ValueTask Write<TEntity>(Level level,
										   int eventId,
										   string? message,
										   ImmutableArray<LoggingParameter> messageParameters,
										   TEntity entity)
	{
		if (_logEnrichers.IsDefault || _entityParserHandlers.IsDefault)
		{
			try
			{
				_entityParserHandlers = await EntityParserHandlers.ToImmutableArrayAsync().ConfigureAwait(false);
				_logEnrichers = await LogEnrichers.ToImmutableArrayAsync().ConfigureAwait(false);
			}
			catch (ObjectDisposedException)
			{
				// A service shared by the container outlives the scope its logger came from. The record is still written: the session
				// of that scope is over, so there is nothing to add to it but an exception.
				_entityParserHandlers = ExceptionOnly;
				_logEnrichers = [];
			}
			catch (Exception ex)
			{
				// This record is written without them, the next one tries to get them again.
				ReportFailure(ex);
			}
		}

		foreach (var logWriter in LogWriters)
		{
			try
			{
				if (logWriter.IsEnabled(level))
				{
					var properties = entity is not Empty ? EnumerateProperties(logWriter, entity) : null;
					var parameters = EnumerateParameters(logWriter, messageParameters, properties);

					await logWriter.Write(level, eventId, message, parameters).ConfigureAwait(false);
				}
			}
			catch (Exception ex)
			{
				ReportFailure(ex);
			}
		}

		foreach (var logWriter in NonGenericLogWriters)
		{
			try
			{
				if (logWriter.IsEnabled(typeof(TSource), level))
				{
					var properties = entity is not Empty ? EnumerateProperties(logWriter, typeof(TSource), entity) : null;
					var parameters = EnumerateParameters(logWriter, typeof(TSource), messageParameters, properties);

					await logWriter.Write(typeof(TSource), level, eventId, message, parameters).ConfigureAwait(false);
				}
			}
			catch (Exception ex)
			{
				ReportFailure(ex);
			}
		}
	}

	private IEnumerable<LoggingParameter> EnumerateProperties<TEntity>(ILogProvider<TSource> logProvider, TEntity entity)
	{
		foreach (var entityParserHandler in _entityParserHandlers.IsDefault ? ExceptionOnly : _entityParserHandlers)
		{
			if (logProvider.IsEnabled(entityParserHandler.Level))
			{
				foreach (var parameter in Collect(() => entityParserHandler.EnumerateProperties(entity)))
				{
					yield return parameter;
				}
			}
		}
	}

	private IEnumerable<LoggingParameter> EnumerateProperties<TEntity>(ILogProvider logProvider, Type source, TEntity entity)
	{
		foreach (var entityParserHandler in _entityParserHandlers.IsDefault ? ExceptionOnly : _entityParserHandlers)
		{
			if (logProvider.IsEnabled(source, entityParserHandler.Level))
			{
				foreach (var parameter in Collect(() => entityParserHandler.EnumerateProperties(entity)))
				{
					yield return parameter;
				}
			}
		}
	}

	private IEnumerable<LoggingParameter> EnumerateParameters(ILogProvider<TSource> logProvider,
															  ImmutableArray<LoggingParameter> parameters = default,
															  IEnumerable<LoggingParameter>? entityProperties = null)
	{
		if (!parameters.IsDefaultOrEmpty)
		{
			foreach (var parameter in parameters)
			{
				yield return parameter;
			}
		}

		if (entityProperties is not null)
		{
			foreach (var parameter in entityProperties)
			{
				yield return parameter with { Namespace = @"prop" };
			}
		}

		foreach (var enricher in _logEnrichers.IsDefault ? [] : _logEnrichers)
		{
			if (logProvider.IsEnabled(enricher.Level))
			{
				var ns = enricher.Namespace ?? enricher.GetType().Name;

				foreach (var parameter in Collect(enricher.EnumerateProperties))
				{
					yield return parameter with { Namespace = ns };
				}
			}
		}
	}

	private IEnumerable<LoggingParameter> EnumerateParameters(ILogProvider logProvider,
															  Type source,
															  ImmutableArray<LoggingParameter> parameters = default,
															  IEnumerable<LoggingParameter>? entityProperties = null)
	{
		if (!parameters.IsDefaultOrEmpty)
		{
			foreach (var parameter in parameters)
			{
				yield return parameter;
			}
		}

		if (entityProperties is not null)
		{
			foreach (var parameter in entityProperties)
			{
				yield return parameter with { Namespace = @"prop" };
			}
		}

		foreach (var enricher in _logEnrichers.IsDefault ? [] : _logEnrichers)
		{
			if (logProvider.IsEnabled(source, enricher.Level))
			{
				var ns = enricher.Namespace ?? enricher.GetType().Name;

				foreach (var parameter in Collect(enricher.EnumerateProperties))
				{
					yield return parameter with { Namespace = ns };
				}
			}
		}
	}

	/// <summary>
	///     The properties of one source, before the provider sees any: a source that fails keeps those it gave and costs
	///     nothing else.
	/// </summary>
	private static List<LoggingParameter> Collect(Func<IEnumerable<LoggingParameter>?> source)
	{
		var properties = new List<LoggingParameter>();

		try
		{
			foreach (var property in source() ?? [])
			{
				properties.Add(property);
			}
		}
		catch (Exception ex)
		{
			ReportFailure(ex);
		}

		return properties;
	}

	private sealed class ExceptionHandler : EntityParserBase<Exception>
	{
		protected override IEnumerable<LoggingParameter> EnumerateProperties(Exception exception)
		{
			yield return new LoggingParameter(name: @"Exception", exception);
		}
	}
}
