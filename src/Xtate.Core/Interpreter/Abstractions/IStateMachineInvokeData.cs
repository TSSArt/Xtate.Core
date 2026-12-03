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

namespace Xtate.Interpreter;

/// <summary>
///     The data the runtime gives a state machine and the machines it invokes: key-values that the services working for
///     the
///     machine set and the machine itself cannot change (<c>_x.invoke</c> shows them read-only). A machine created by
///     <c>&lt;invoke&gt;</c> starts with a copy of the invoke data of the machine that invokes it, as it is at that
///     moment; a
///     change made later is not seen by the machines already running below. A machine started by the host or by
///     <c>&lt;start&gt;</c> starts with none. Unlike <see cref="IStateMachineHostData" />, which the host fixes when it
///     starts a machine, the invoke data change while the machine runs; a persisted machine keeps them across a restart.
/// </summary>
public interface IStateMachineInvokeData
{
	/// <summary>
	///     An object (a constant <see cref="DataModelList" />) or <see cref="DataModelValue.Undefined" /> when there is
	///     none.
	/// </summary>
	DataModelValue InvokeData { get; }

	/// <summary>
	///     Sets one property, keeping the others. The new value is seen once it is stored: for a persisted machine, after it
	///     was written. Concurrent calls are applied one after the other.
	/// </summary>
	ValueTask SetInvokeDataProperty([Localizable(false)] string property, DataModelValue value);
}
