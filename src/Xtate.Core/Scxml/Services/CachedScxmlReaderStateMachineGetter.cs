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

using Xtate.StateMachine;
using Xtate.StateMachine.Validator;

namespace Xtate.Scxml.Services;

public class CachedScxmlReaderStateMachineGetter : ScxmlReaderStateMachineGetter
{
	public required StateMachineCache? StateMachineCache { private get; [SetByIoC] init; }

	public required IScxmlStateMachine CachedScxmlStateMachine { private get; [SetByIoC] init; }

	public required IXIncludeOptions? CachedXIncludeOptions { private get; [SetByIoC] init; }

	public required IErrorProcessor ErrorProcessor { private get; [SetByIoC] init; }

	// With XInclude the result depends on the location, on the included resources and on the permission to load them, not on the text alone.
	public override ValueTask<IStateMachine> GetStateMachine() =>
		CachedXIncludeOptions?.XIncludeAllowed != true && StateMachineCache is not null && CachedScxmlStateMachine is IKeyableStateMachine keyableStateMachine
			? StateMachineCache.GetOrAdd(keyableStateMachine.Key, ErrorProcessor, static getter => getter.LoadStateMachine(), this)
			: base.GetStateMachine();

	private ValueTask<IStateMachine> LoadStateMachine() => base.GetStateMachine();
}
