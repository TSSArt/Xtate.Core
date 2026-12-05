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
using Xtate.DataTypes;
using Xtate.Interpreter;

namespace Xtate.StateMachineHost;

public interface IStateMachineController : IExternalService, IEventDispatcher
{
	/// <summary>
	///     Destroys the machine and waits until it ended. Its result is <see cref="StateMachineDestroyedException" />, whose
	///     inner exception is <paramref name="reason" /> when the caller gives one.
	/// </summary>
	ValueTask Destroy(Exception? reason = null);

	/// <summary>
	///     The reason the machine is destroyed with (<see cref="IStateMachineInterpreter.DestroyReason" />): the one given to
	///     <see cref="Destroy" />, or the unhandled error it destroyed itself on. The machines this one invoked are destroyed
	///     with it when it cancels their invokes (<see cref="IStateMachineCollection.DestroyInvoked" />).
	/// </summary>
	Exception? DestroyReason { get; }

	/// <summary>
	///     Updates one property of the runtime data of the machine (
	///     <see cref="IStateMachineRuntimeData.UpdateRuntimeDataProperty{TResult}" />).
	/// </summary>
	ValueTask<TResult> UpdateRuntimeDataProperty<TResult>([Localizable(false)] string property, Func<DataModelValue, (DataModelValue Value, TResult Result)> update);
}
