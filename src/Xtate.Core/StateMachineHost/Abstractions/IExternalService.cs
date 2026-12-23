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

namespace Xtate.StateMachineHost;

public interface IExternalService
{
	/// <summary>
	///     The result of the service. It ends, cancelled if need be, once the scope of the service is disposed: the suspend of
	///     the invoking machine waits for it.
	/// </summary>
	ValueTask<DataModelValue> GetResult();

	/// <summary>
	///     Destroys the service: its invoke is cancelled, and its scope is disposed right after. <paramref name="reason" /> is
	///     the reason the invoking machine is destroyed with, when that is why the invoke is cancelled.
	/// </summary>
	ValueTask Destroy(Exception? reason = null);
}
