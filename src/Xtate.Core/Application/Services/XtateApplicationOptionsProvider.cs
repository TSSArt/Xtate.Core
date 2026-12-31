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

using Xtate.IoC.Options;
using Xtate.Persistence;

namespace Xtate;

/// <summary>
///     Gives every state machine the options of the application. A state machine can have options of its own on top of
///     them.
/// </summary>
[InstantiatedByIoC]
public class XtateApplicationOptionsProvider(IOptions<XtateApplicationOptions> options) : IConfigureOptions<StateMachineOptions.StateMachineOptions>, IFileStorageOptions
{
	private readonly XtateApplicationOptions _options = options.Value;

#region Interface IConfigureOptions<StateMachineOptions>

	public ValueTask Configure(StateMachineOptions.StateMachineOptions stateMachineOptions)
	{
		stateMachineOptions.PersistenceLevel = _options.PersistenceLevel;
		stateMachineOptions.UnhandledErrorBehaviour = _options.UnhandledErrorBehaviour;
		stateMachineOptions.DestroyOnIdleTimeout = _options.DestroyOnIdleTimeout;
		stateMachineOptions.SuspendOnIdleTimeout = _options.SuspendOnIdleTimeout;
		stateMachineOptions.XIncludeAllowed = _options.XIncludeAllowed;
		stateMachineOptions.XIncludeMaxNestingLevel = _options.XIncludeMaxNestingLevel;

		return default;
	}

#endregion

#region Interface IFileStorageOptions

	string IFileStorageOptions.Directory => _options.PersistenceDirectory ?? throw new InvalidOperationException(Resources.Exception_PersistenceDirectoryIsNotSet);

#endregion
}
