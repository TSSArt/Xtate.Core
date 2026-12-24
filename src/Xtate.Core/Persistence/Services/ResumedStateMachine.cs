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

using Xtate.Class;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence.DependencyInjection;
using Xtate.StateMachine;

namespace Xtate.Persistence.Services;

public class ResumedStateMachine : StateMachineClass
{
	/// <summary>
	///     The host data and the inherited invoke data read from the storage of the machine. One instance for the machine: the
	///     services it invokes ask for them from their own scopes, and must get these values, not a new reader of the storage.
	/// </summary>
	private readonly ResumedStateMachineData _data = new();

	public ResumedStateMachine(SessionId sessionId) => SessionId = sessionId;

	public override void AddServices(IServiceCollection services)
	{
		base.AddServices(services);

		services.AddModule<PersistenceModule>();

		// A machine with actions of code cannot be read from the storage: the host that resumes it has it in its container.
		services.AddSharedFactory<ResumedStateMachineGetter>(SharedWithin.Scope).For<IStateMachine>(Option.IfNotRegistered).For<IStateMachineLocation>().For<IStateMachineArguments>();
		services.AddForwarding(_ => _data);
		services.AddForwarding<IStateMachineHostData>(_ => _data);
		services.AddForwarding<IStateMachineInheritedInvokeData>(_ => _data);
	}
}
