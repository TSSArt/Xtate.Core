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

using System.ComponentModel;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.StateMachine;

namespace Xtate.StateMachineHost;

public interface IStateMachineCollection
{
	void Register(SessionId sessionId);

	void SetController(SessionId sessionId, IStateMachineController controller);

	void Unregister(SessionId sessionId);

	ValueTask Dispatch(SessionId sessionId, IIncomingEvent incomingEvent, CancellationToken token);

	/// <summary>
	///     Destroys the machine of the session, if it runs, and waits until it ended. Its result is
	///     <see cref="StateMachineDestroyedException" />, whose inner exception is <paramref name="reason" /> when the caller
	///     gives one.
	/// </summary>
	ValueTask Destroy(SessionId sessionId, Exception? reason = null);

	/// <summary>
	///     Destroys the machine of the session that the machine of <paramref name="parentSessionId" /> invoked, when that invoke
	///     is cancelled. While the parent is destroyed, its <see cref="IStateMachineController.DestroyReason" /> is the reason,
	///     so a destroyed root ends its whole tree with the reason of its caller.
	/// </summary>
	ValueTask DestroyInvoked(SessionId parentSessionId, SessionId sessionId);

	/// <summary>
	///     Updates one property of the runtime data (<see cref="IStateMachineRuntimeData.UpdateRuntimeDataProperty{TResult}" />)
	///     that the machine of the session works on: for an invoked machine, the object of the machine that started its tree.
	///     Fails with <see cref="KeyNotFoundException" /> when no machine of the session runs, so a change is never lost
	///     unnoticed.
	/// </summary>
	ValueTask<TResult> UpdateRuntimeDataProperty<TResult>(SessionId sessionId,
														  [Localizable(false)] string property,
														  Func<DataModelValue, (DataModelValue Value, TResult Result)> update);
}
