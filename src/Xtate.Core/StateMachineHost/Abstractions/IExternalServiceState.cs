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

namespace Xtate.StateMachineHost;

/// <summary>
///     What an external service keeps for itself while its invoke runs: key-values only the service reads and sets. The
///     runtime keeps them as long as the invoke runs, a persisted machine across a restart too, and drops them when the
///     invoke ends (done, failed or cancelled). A service that runs again after a restart reads what it set before it, so
///     it
///     knows what it did already. A machine does not see them.
/// </summary>
public interface IExternalServiceState
{
	/// <summary>
	///     An object (a constant <see cref="DataModelList" />) or <see cref="DataModelValue.Undefined" /> when nothing
	///     was set.
	/// </summary>
	DataModelValue State { get; }

	/// <summary>
	///     Sets one property, keeping the others. It returns when the value is stored: for a persisted machine, after it was
	///     written. Concurrent calls are applied one after the other.
	/// </summary>
	ValueTask SetStateProperty([Localizable(false)] string property, DataModelValue value);
}
