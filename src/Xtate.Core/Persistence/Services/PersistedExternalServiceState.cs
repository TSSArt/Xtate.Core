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
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>The state of one invoke of a persisted machine: the scope manager writes it into the record of the invoke.</summary>
internal sealed class PersistedExternalServiceState(PersistedExternalServiceScopeManager scopeManager, PersistedInvokeData invokeData) : ExternalServiceState(invokeData.State)
{
	protected override ValueTask Store(DataModelList state) => scopeManager.StoreState(invokeData, state);
}
