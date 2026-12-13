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

using System.Threading.Channels;
using Xtate.DataModel;

namespace Xtate.Interpreter.Services;

public class EventQueue : IEventReader, IEventDispatcher, IDisposable
{
	private readonly Channel<IIncomingEvent> _channel;

	public EventQueue() : this(Channel.CreateUnbounded<IIncomingEvent>()) { }

	protected EventQueue(Channel<IIncomingEvent> channel) => _channel = channel;

	/// <summary>Whether no event waits to be read.</summary>
	protected bool IsEmpty => Count == 0;

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);
		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IEventDispatcher

	public virtual ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token) => _channel.Writer.WriteAsync(incomingEvent, token);

#endregion

#region Interface IEventReader

	public virtual bool TryReadEvent([MaybeNullWhen(false)] out IIncomingEvent incomingEvent) => _channel.Reader.TryRead(out incomingEvent);

	public ValueTask<bool> WaitToEvent() => _channel.Reader.WaitToReadAsync();

	public void Complete() => _channel.Writer.TryComplete();

	public int Count => _channel.Reader.Count;

#endregion

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			_channel.Writer.TryComplete();
		}
	}
}
