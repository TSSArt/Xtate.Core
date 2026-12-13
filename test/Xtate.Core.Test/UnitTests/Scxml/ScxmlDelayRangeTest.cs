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

using System.IO;
using System.Xml;
using Xtate.IoC;
using Xtate.Scxml;
using Xtate.Scxml.DependencyInjection;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Scxml;

[TestClass]
public class ScxmlDelayRangeTest
{
	[TestMethod]
	[Ignore("ScxmlDirector.AsMilliseconds: the seconds of delay=\"5000000s\" are multiplied by 1000 unchecked, so the delay is silently read as 705032704 ms instead of being refused")]
	public async Task SendDelayInSecondsBeyondTheRangeOfMilliseconds_IsRefused()
	{
		const string xml = "<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><state id='work'><onentry><send event='out' delay='5000000s'/></onentry></state></scxml>";
		await using var container = Container.Create<ScxmlModule>();
		var deserializer = await container.GetRequiredService<IScxmlDeserializer>();
		using var text = new StringReader(xml);
		using var reader = XmlReader.Create(text, new XmlReaderSettings { Async = true });

		IStateMachine model;

		try
		{
			model = await deserializer.Deserialize(reader);
		}
		catch (Exception)
		{
			return;
		}

		var send = (ISend)((IState)model.States[0]).OnEntry[0].Action[0];

		Assert.Fail($"The delay of 5000000 seconds was accepted as {send.DelayMs} ms.");
	}
}
