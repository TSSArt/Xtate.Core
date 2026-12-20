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

using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.StateMachine;

namespace Xtate.Interpreter.Services;

/// <summary>
///     The name of the state machine, for a record of any source in its scope. The name does not change once the state
///     machine
///     is loaded, so a record written on any thread may read it.
/// </summary>
public class StateMachineNameLogEnricher<TSource> : ILogEnricher<TSource>
{
	public required Existed<IStateMachine> StateMachine { private get; [SetByIoC] init; }

#region Interface ILogEnricher<TSource>

	public IEnumerable<LoggingParameter> EnumerateProperties()
	{
		if (StateMachine()?.Name is { Length: > 0 } name)
		{
			yield return new LoggingParameter(name: @"StateMachineName", name);
		}
	}

	public string Namespace => @"ctx";

	public Level Level => Level.Debug;

#endregion
}
