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

using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Logging.Provider;
using Xtate.StateMachine;

namespace Xtate.Interpreter.Services;

[InstantiatedByIoC]
public class OutgoingEventEntityParser : EntityParserBase<IOutgoingEvent>
{
	protected override IEnumerable<LoggingParameter> EnumerateProperties(IOutgoingEvent outgoingEvent)
	{
		if (!outgoingEvent.Name.IsDefault)
		{
			yield return new LoggingParameter(name: @"EventName", outgoingEvent.Name);
		}

		if (outgoingEvent.SendId is { } sendId)
		{
			yield return new LoggingParameter(name: @"SendId", sendId);
		}

		if (outgoingEvent.Type is { } type)
		{
			yield return new LoggingParameter(name: @"EventType", type);
		}

		if (outgoingEvent.Target is { } target)
		{
			yield return new LoggingParameter(name: @"Target", target.ToLogString());
		}

		if (outgoingEvent.DelayMs is var delayMs and > 0)
		{
			yield return new LoggingParameter(name: @"DelayMs", delayMs);
		}
	}
}
