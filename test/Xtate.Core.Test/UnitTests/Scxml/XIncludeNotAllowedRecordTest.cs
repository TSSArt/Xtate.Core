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
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Scxml;
using Xtate.Scxml.DependencyInjection;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Scxml;

[TestClass]
public class XIncludeNotAllowedRecordTest
{
	private const int XIncludeNotAllowedEventId = 16501;

	[TestMethod]
	public async Task IncludeInsideDataWithoutThePermission_IsADebugRecordWithTheLocation()
	{
		var entry = (await Deserialize(
				"<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><datamodel><data id='d'><xi:include xmlns:xi='http://www.w3.org/2001/XInclude' href='part.xml'/></data></datamodel><final id='done'/></scxml>"))
			.Single(XIncludeNotAllowedEventId);

		Assert.AreEqual(Level.Debug, entry.Level);
		Assert.Contains(substring: "Location: [https://host.example/machine.scxml]", entry.Message!);
		Assert.DoesNotContain(substring: "SECRET-VALUE", entry.Message!);
	}

	[TestMethod]
	public async Task DocumentWithoutXInclude_WritesNothing()
	{
		var log = await Deserialize("<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><final id='done'/></scxml>");

		Assert.IsFalse(log.Has(XIncludeNotAllowedEventId));
	}

	private static async Task<RecordingLog> Deserialize(string xml)
	{
		var log = new RecordingLog();
		var monitor = new RecordingTaskMonitor();
		await using var container = Container.Create<ScxmlModule>(services =>
																  {
																	  services.AddConstant<ILogProvider>(log);
																	  services.AddConstant<ITaskMonitor>(monitor);
																  });
		var deserializer = await container.GetRequiredService<IScxmlDeserializer>();
		using var text = new StringReader(xml);
		using var reader = XmlReader.Create(text, new XmlReaderSettings { Async = true }, baseUri: "https://user:SECRET-VALUE@host.example/machine.scxml?token=SECRET-VALUE");

		await deserializer.Deserialize(reader);
		await monitor.WhenAll();

		return log;
	}
}
