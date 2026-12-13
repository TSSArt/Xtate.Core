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

using Xtate.Logging.Internal;

namespace Xtate.Logging;

public interface ILogger
{
	IFormatProvider? FormatProvider { get; }

	bool IsEnabled(Level level);
}

/// <summary>
///     Writes log entries attributed to <typeparamref name="TSource" />.
/// </summary>
/// <remarks>
///     <para>
///         No member throws and no write returns a faulted task: a log that fails loses its record and changes nothing for
///         the
///         caller. Every implementation keeps this promise, and the callers build on it: a denial stays a denial and a
///         booking
///         is kept, whatever the log does. What the caller passes is computed by the caller and may still throw.
///     </para>
///     <para>
///         The <c>formattedMessage</c> overloads take an interpolated string. If the level is disabled, the
///         message is not built and the interpolation holes are not evaluated. If it is enabled, each hole is
///         rendered into the message text and also captured as a structured <see cref="Provider.LoggingParameter" />.
///     </para>
///     <para>Each hole is written as <c>{value[,alignment][:formatClause]}</c>. The format clause can take two forms:</para>
///     <list type="table">
///         <listheader>
///             <term>Hole</term>
///             <description>Parameter name / format</description>
///         </listheader>
///         <item>
///             <term><c>{value}</c>, <c>{value:F2}</c></term>
///             <description>
///                 Name is the source text of the expression (<c>value</c>); format is the clause as written
///                 (<c>F2</c>) or <see langword="null" />.
///             </description>
///         </item>
///         <item>
///             <term>
///                 <c>{item.Name:@name}</c>
///             </term>
///             <description>
///                 A clause that starts with <c>@</c> sets the name explicitly (<c>name</c>) and the format is
///                 <see langword="null" />. Use it when the expression is not a good parameter name, such as a member
///                 access,
///                 a method call or a cast.
///             </description>
///         </item>
///         <item>
///             <term>
///                 <c>{value:@amount|F2}</c>
///             </term>
///             <description>
///                 Text between <c>@</c> and the first <c>|</c> is the name (<c>amount</c>); everything after the
///                 <c>|</c> is the real format (<c>F2</c>), used for the message text and stored in
///                 <see cref="Provider.LoggingParameter.Format" />.
///             </description>
///         </item>
///         <item>
///             <term>
///                 <c>{value:@|F2}</c>
///             </term>
///             <description>An empty name falls back to the expression text; the format after <c>|</c> still applies.</description>
///         </item>
///     </list>
///     <para>
///         Values are formatted with <see cref="ILogger.FormatProvider" /> (invariant culture by default). Alignment
///         works as in ordinary interpolation, e.g. <c>{index,5:@position|D3}</c>. A format clause cannot contain <c>}</c>
///         ,
///         and a name cannot contain <c>|</c>. Pick stable names: structured log sinks use them as property keys.
///     </para>
///     <example>
///         <code>
/// await logger.Write(Level.Debug, ItemReadEventId, $"Item {item.Name:@name} has amount {value:@amount|F2}");
/// // Message:    "Item Sample has amount 12.35"
/// // Parameters: name = "Sample" (format null), amount = 12.3456 (format "F2")
///         </code>
///     </example>
/// </remarks>
public interface ILogger<[UsedImplicitly] TSource> : ILogger
{
	/// <summary>Writes a plain message with no structured parameters.</summary>
	ValueTask Write(Level level, int eventId, string? message);

	/// <summary>Writes a plain message and an entity, which registered entity parsers turn into extra parameters.</summary>
	ValueTask Write<TEntity>(Level level,
							 int eventId,
							 string? message,
							 TEntity entity);

	/// <summary>
	///     Writes an interpolated message. Every hole becomes a structured parameter. See the type remarks for the
	///     <c>{value:@name|format}</c> syntax.
	/// </summary>
	ValueTask Write(Level level, int eventId, [InterpolatedStringHandlerArgument("", "level")] LoggingInterpolatedStringHandler formattedMessage);

	/// <summary>
	///     Writes an interpolated message and an entity. Every hole becomes a structured parameter, and entity
	///     parsers add more. See the type remarks for the <c>{value:@name|format}</c> syntax.
	/// </summary>
	ValueTask Write<TEntity>(Level level,
							 int eventId,
							 [InterpolatedStringHandlerArgument("", "level")]
							 LoggingInterpolatedStringHandler formattedMessage,
							 TEntity entity);
}
