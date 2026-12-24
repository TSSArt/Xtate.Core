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

using Xtate.DataModel;
using Xtate.Interpreter.Services;
using Xtate.Logging;

namespace Xtate.Persistence.Services;

/// <summary>
///     The external queue of a persisted state machine. An event stays in the storage after it is read, until the context
///     of the machine has written that it was processed (<see cref="ConsumedEvents" />).
/// </summary>
[InstantiatedByIoC]
public class PersistedEventQueue : EventQueue, IAsyncDisposable
{
	private const int ShrinkFailedEventId = 15221;

	private readonly PersistedChannel<IIncomingEvent> _channel;

	private readonly ITransactionalStorage _storage;

	private volatile bool _disposed;

	[CalledByIoC]
	public PersistedEventQueue(ITransactionalStorage storage) : this(storage, new PersistedChannel<IIncomingEvent>(storage, PersistedIncomingEvent.Store, PersistedIncomingEvent.Restore)) { }

	private PersistedEventQueue(ITransactionalStorage storage, PersistedChannel<IIncomingEvent> channel) : base(channel)
	{
		_storage = storage;
		_channel = channel;
	}

	public required ILogger<PersistedEventQueue> Logger { private get; [SetByIoC] init; }

	/// <summary>The number of the event read last. Events are numbered from one in the order they were dispatched.</summary>
	public int LastReadEvent => _channel.LastRead;

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

	/// <summary>The events up to <paramref name="number" /> are processed: they are not read again, also after a resume.</summary>
	public void ConsumedEvents(int number) => _channel.Consumed(number);

	/// <remarks>The event is accepted once it is stored: a storage that cannot be shrunk after that loses nothing.</remarks>
	public override async ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token)
	{
		await base.Dispatch(incomingEvent, token).ConfigureAwait(false);

		try
		{
			await _channel.Shrink().ConfigureAwait(false);
		}
		catch (Exception ex) when (_disposed && ex is OperationCanceledException or ObjectDisposedException)
		{
			// The state machine ended meanwhile and took its storage with it: an interrupted shrink is read at the next start.
		}
		catch (Exception ex)
		{
			await Logger.Write(Level.Warning, ShrinkFailedEventId, message: @"Storage of the external queue is not shrunk, the queue goes on.", ex).ConfigureAwait(false);
		}
	}

	protected override void Dispose(bool disposing)
	{
		_disposed = true;

		if (disposing)
		{
			_storage.Dispose();
		}

		base.Dispose(disposing);
	}

	protected virtual ValueTask DisposeAsyncCore()
	{
		_disposed = true;

		return _storage.DisposeAsync();
	}
}
