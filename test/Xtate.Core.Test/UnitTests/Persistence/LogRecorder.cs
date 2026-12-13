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

using System.Globalization;
using System.Threading;
using Xtate.Logging;
using Xtate.Logging.Internal;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>Keeps what is written to <see cref="ILogger{TSource}" />: level, event id and text. For tests of log records.</summary>
internal sealed class LogRecorder<TSource> : ILogger<TSource>
{
	private readonly List<(int EventId, TaskCompletionSource Source)> _waiters = [];

	public List<(Level Level, int EventId, string? Message, object? Entity)> Records { get; } = [];

#region Interface ILogger

	public bool IsEnabled(Level level) => true;

	public IFormatProvider FormatProvider => CultureInfo.InvariantCulture;

#endregion

#region Interface ILogger<TSource>

	public ValueTask Write(Level level, int eventId, string? message) => Add(level, eventId, message, entity: null);

	public ValueTask Write<TEntity>(Level level,
									int eventId,
									string? message,
									TEntity entity) =>
		Add(level, eventId, message, entity);

	public ValueTask Write(Level level, int eventId, LoggingInterpolatedStringHandler formattedMessage) => Add(level, eventId, formattedMessage.ToString(out _), entity: null);

	public ValueTask Write<TEntity>(Level level,
									int eventId,
									LoggingInterpolatedStringHandler formattedMessage,
									TEntity entity) =>
		Add(level, eventId, formattedMessage.ToString(out _), entity);

#endregion

	/// <summary>Completes when a record with the event id is written, or at once when it is written already.</summary>
	public Task WaitFor(int eventId)
	{
		lock (Records)
		{
			if (Records.Any(record => record.EventId == eventId))
			{
				return Task.CompletedTask;
			}

			var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			_waiters.Add((eventId, source));

			// The test does not hang when the record is never written.
			new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token.Register(() => source.TrySetCanceled());

			return source.Task;
		}
	}

	private ValueTask Add(Level level,
						  int eventId,
						  string? message,
						  object? entity)
	{
		lock (Records)
		{
			Records.Add((level, eventId, message, entity));

			foreach (var waiter in _waiters.Where(waiter => waiter.EventId == eventId))
			{
				waiter.Source.TrySetResult();
			}
		}

		return ValueTask.CompletedTask;
	}
}
