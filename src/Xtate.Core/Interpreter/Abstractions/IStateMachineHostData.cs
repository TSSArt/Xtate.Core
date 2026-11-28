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

/// <summary>
///     The data the host gives a state machine: key-values the machine itself cannot change (<c>_x.host</c> shows them
///     read-only). A state machine that is invoked or started gets the host data of the one that invokes or starts it,
///     unless the starter gives other values (see <see cref="StateMachineHostData.Combine" />). The services that work for
///     a machine read it from the scope of the machine, so a value the host put there cannot be forged from SCXML.
/// </summary>
public interface IStateMachineHostData
{
	/// <summary>
	///     An object (a constant <see cref="DataModelList" />) or <see cref="DataModelValue.Undefined" /> when there is
	///     none.
	/// </summary>
	DataModelValue HostData { get; }
}
