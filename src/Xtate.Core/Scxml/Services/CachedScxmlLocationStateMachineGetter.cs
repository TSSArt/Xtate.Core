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

using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;

namespace Xtate.Scxml.Services;

[InstantiatedByIoC]
public class CachedScxmlLocationStateMachineGetter : ScxmlLocationStateMachineGetter
{
	private const int CachedDocumentUsedEventId = 16502;

	private bool _isLoaded;

	public required ILogger<CachedScxmlLocationStateMachineGetter> Logger { private get; [SetByIoC] init; }

	public required StateMachineCache? StateMachineCache { private get; [SetByIoC] init; }

	public required IStateMachineLocation CachedStateMachineLocation { private get; [SetByIoC] init; }

	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

	public required IXIncludeOptions? CachedXIncludeOptions { private get; [SetByIoC] init; }

	public required IErrorProcessor ErrorProcessor { private get; [SetByIoC] init; }

	public override async ValueTask<IStateMachine> GetStateMachine()
	{
		// Only an embedded document never changes behind its address: a file, a web document or a stored definition does. With XInclude the
		// result depends on the included resources too.
		if (StateMachineCache is null || CachedXIncludeOptions?.XIncludeAllowed == true || CachedStateMachineLocation.Location is not { IsAbsoluteUri: true, Scheme: @"res" or @"resx" } location)
		{
			return await base.GetStateMachine().ConfigureAwait(false);
		}

		// The permissions are checked while a document is loaded: a cached one is only for a state machine with the same permissions.
		var key = (location, SecurityContext.Permissions);

		var stateMachine = await StateMachineCache.GetOrAdd(key, ErrorProcessor, static getter => getter.LoadStateMachine(), this).ConfigureAwait(false);

		if (!_isLoaded)
		{
			await Logger.Write(Level.Debug, CachedDocumentUsedEventId, $@"The document is not loaded, its cached state machine is used. Location: [{location.ToLogString():@location}]")
						.ConfigureAwait(false);
		}

		return stateMachine;
	}

	private ValueTask<IStateMachine> LoadStateMachine()
	{
		_isLoaded = true;

		return base.GetStateMachine();
	}
}
