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

using Xtate.DataTypes;

namespace Xtate.Interpreter;

public interface IStateMachineInterpreter
{
	ValueTask<DataModelValue> Run();

	/// <summary>
	///     Ends the machine: it fails with <see cref="StateMachineDestroyedException" />, whose inner exception is
	///     <paramref name="reason" /> when the caller gives one.
	/// </summary>
	void TriggerDestroySignal(Exception? reason = null);

	/// <summary>
	///     The reason the machine is destroyed with, once it is: the one given to <see cref="TriggerDestroySignal" />, also
	///     when the machine destroys itself on an unhandled error. <see langword="null" /> while it is not destroyed or when
	///     no reason was given.
	/// </summary>
	Exception? DestroyReason { get; }
}
