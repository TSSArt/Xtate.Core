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

using System.Xml;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
using Xtate.TaskMonitor;

namespace Xtate.Scxml.Services;

public class ScxmlDeserializer : IScxmlDeserializer
{
	private const int XIncludeNotAllowedEventId = 16501;

	public required ILogger<ScxmlDeserializer> Logger { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required Func<XmlReader, ValueTask<ScxmlDirector>> ScxmlDirectorFactory { private get; [SetByIoC] init; }

	public required Func<XmlReader, ValueTask<XIncludeReader>> XIncludeReaderFactory { private get; [SetByIoC] init; }

	public required IStateMachineValidator StateMachineValidator { private get; [SetByIoC] init; }

	public required IXIncludeOptions? XIncludeOptions { private get; [SetByIoC] init; }

#region Interface IScxmlDeserializer

	public async ValueTask<IStateMachine> Deserialize(XmlReader xmlReader)
	{
		var baseUri = xmlReader.BaseURI;
		var allowed = XIncludeOptions?.XIncludeAllowed == true;

		if (allowed)
		{
			xmlReader = await XIncludeReaderFactory(xmlReader).ConfigureAwait(false);
		}

		var scxmlDirector = await ScxmlDirectorFactory(xmlReader).ConfigureAwait(false);

		var stateMachine = await scxmlDirector.ConstructStateMachine().ConfigureAwait(false);

		// A reader puts every namespace it meets into its name table, and without XIncludeReader nobody else asks for this one.
		if (!allowed && xmlReader.NameTable.Get(XIncludeReader.XInclude1Ns) is not null)
		{
			var location = Uri.TryCreate(baseUri, UriKind.Absolute, out var uri) ? uri.ToLogString() : null;

			// Not awaited: the state machine itself is made here, and the enrichers of the interpreter wait for that state machine.
			Logger.Write(
					  Level.Debug,
					  XIncludeNotAllowedEventId,
					  $@"The document declares the XInclude namespace, but XInclude is not allowed: its include elements are not processed. Location: [{location:@location}]")
				  .Forget(TaskMonitor);
		}

		StateMachineValidator.Validate(stateMachine);

		return stateMachine;
	}

#endregion
}
