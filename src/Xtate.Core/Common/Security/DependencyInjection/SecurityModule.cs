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

using Xtate.IoBoundTask;
using Xtate.IoBoundTask.DependencyInjection;
using Xtate.IoC;
using Xtate.Security.Services;

namespace Xtate.Security.DependencyInjection;

/// <summary>
///     The security context of the host (<see cref="SecurityContext.FullAccess" />) for everything that runs outside a
///     state
///     machine; the scope of a state machine registers its own. The I/O-bound threads are given out according to the
///     context of the scope.
/// </summary>
[InstantiatedByIoC]
public class SecurityModule : Module<IoBoundTaskModule>
{
	protected override void AddServices()
	{
		Services.AddConstant(SecurityContext.FullAccess);
		Services.AddSharedImplementation<GuardedIoBoundTask>(SharedWithin.Scope).For<IIoBoundTask>();
	}
}
