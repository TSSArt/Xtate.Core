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

using System.Globalization;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.StateMachine;

namespace Xtate.Interpreter.Services;

public class OutgoingEventVerboseEntityParser() : EntityParserBase<IOutgoingEvent>(Level.Verbose)
{
	public required Existed<IDataModelHandler> DataModelHandler { private get; [SetByIoC] init; }

	protected override IEnumerable<LoggingParameter> EnumerateProperties(IOutgoingEvent outgoingEvent)
	{
		if (!outgoingEvent.Data.IsUndefined)
		{
			yield return new LoggingParameter(name: @"Data", outgoingEvent.Data.ToObject());

			yield return new LoggingParameter(name: @"DataText", ConvertToText(outgoingEvent.Data));
		}
	}

	private string ConvertToText(DataModelValue value) => DataModelHandler() is { } dataModelHandler ? dataModelHandler.ConvertToText(value) : value.ToString(CultureInfo.InvariantCulture);
}
