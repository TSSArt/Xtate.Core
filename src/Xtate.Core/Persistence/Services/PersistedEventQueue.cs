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

namespace Xtate.Persistence.Services;

/// <summary>
///     The external queue of a persisted state machine. An event stays in the storage after it is read, until the context
///     of the machine has written that it was processed (<see cref="ConsumedEvents" />).
/// </summary>
[InstantiatedByIoC]
public class PersistedEventQueue : EventQueue, IAsyncDisposable
{
	private readonly PersistedChannel<IIncomingEvent> _channel;

	private readonly ITransactionalStorage _storage;

	[CalledByIoC]
	public PersistedEventQueue(ITransactionalStorage storage) : this(storage, new PersistedChannel<IIncomingEvent>(storage, PersistedIncomingEvent.Store, PersistedIncomingEvent.Restore)) { }

	private PersistedEventQueue(ITransactionalStorage storage, PersistedChannel<IIncomingEvent> channel) : base(channel)
	{
		_storage = storage;
		_channel = channel;
	}

	/// <summary>The number of the event read last. Events are numbered from one in the order they were dispatched.</summary>
	public int LastReadEvent => _channel.LastRead;

	/// <summary>The events up to <paramref name="number" /> are processed: they are not read again, also after a resume.</summary>
	public void ConsumedEvents(int number) => _channel.Consumed(number);

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			_storage.Dispose();
		}

		base.Dispose(disposing);
	}

	protected virtual ValueTask DisposeAsyncCore() => _storage.DisposeAsync();
}
