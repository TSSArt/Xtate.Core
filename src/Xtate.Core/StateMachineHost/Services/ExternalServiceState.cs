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
using Xtate.Interpreter.Services;

namespace Xtate.StateMachineHost.Services;

/// <summary>The state of one invoke of an external service, kept in memory for as long as the invoke runs.</summary>
public class ExternalServiceState : StoredProperties, IExternalServiceState
{
	public ExternalServiceState() { }

	/// <summary>Starts with what an earlier run of the invoke set.</summary>
	protected ExternalServiceState(DataModelValue state) => Restore(state);

#region Interface IExternalServiceState

	public ValueTask SetStateProperty(string property, DataModelValue value) => SetProperty(property, value);

	public DataModelValue State => Properties;

#endregion
}
