// Copyright © 2019-2027 Sergii Artemenko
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
using System.Text;
using System.Xml;
using Xtate.IoC;
using Xtate.NameTable;
using Xtate.Scxml;
using Xtate.Scxml.DependencyInjection;
using Xtate.Scxml.Services;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
#if NET
using Xtate.DataModel.XPath.Internal;
#endif

namespace Xtate.Core.Test.UnitTests.Scxml;

/// <summary>
///     An asynchronous <see cref="XmlReader" /> takes a buffer of 64 KB for any document, so a document that is read
///     without waiting is read synchronously.
/// </summary>
[TestClass]
public class ScxmlReaderModeTest
{
	private const string Document =
		"<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><state id='a'><onentry><log label='l'/><script>a + b</script><send event='e'><content><b xmlns='urn:b'>text</b></content></send></onentry></state><final id='b'/></scxml>";

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task Document_IsReadInBothModes(bool useAsync)
	{
		await using var container = Container.Create<ScxmlModule>();
		var deserializer = await container.GetRequiredService<IScxmlDeserializer>();
		using var reader = XmlReader.Create(new StringReader(Document), new XmlReaderSettings { Async = useAsync });

		var stateMachine = await deserializer.Deserialize(reader);

		Assert.HasCount(expected: 2, stateMachine.States);

		var actions = ((IState)stateMachine.States[0]).OnEntry[0].Action;
		Assert.HasCount(expected: 3, actions);
		Assert.AreEqual(expected: "a + b", ((IScript)actions[1]).Content?.Expression);
		Assert.AreEqual(expected: "<b xmlns=\"urn:b\">text</b>", ((ISend)actions[2]).Content?.Body?.Value);
	}

	[TestMethod]
	public void DocumentInAString_IsReadSynchronously()
	{
		using var reader = CreateGetter(new StringReader(Document), xIncludeAllowed: false).Create();

		Assert.IsFalse(reader.Settings!.Async);
	}

	[TestMethod]
	public void DocumentInAStream_IsReadAsynchronously()
	{
		using var reader = CreateGetter(new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(Document))), xIncludeAllowed: false).Create();

		Assert.IsTrue(reader.Settings!.Async);
	}

	[TestMethod]
	public void DocumentThatMayIncludeOthers_IsReadAsynchronously()
	{
		using var reader = CreateGetter(new StringReader(Document), xIncludeAllowed: true).Create();

		Assert.IsTrue(reader.Settings!.Async, message: "The included resources are loaded the way the document is read.");
	}

#if NET
	[TestMethod]
	public void XmlDataInAString_IsReadWithoutTheBufferOfAnAsynchronousReader()
	{
		// The first call creates what is created once.
		_ = XmlConverter.FromXml("<value/>");

		var before = GC.GetAllocatedBytesForCurrentThread();
		_ = XmlConverter.FromXml("<value/>");
		var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.IsLessThan(32 * 1024L, allocated);
	}
#endif

	private static ReaderGetter CreateGetter(TextReader textReader, bool xIncludeAllowed) =>
		new()
		{
			ScxmlDeserializer = Mock.Of<IScxmlDeserializer>(),
			ScxmlStateMachine = Mock.Of<IScxmlStateMachine>(stateMachine => stateMachine.CreateTextReader() == textReader),
			XmlResolver = new XmlUrlResolver(),
			StateMachineLocation = null,
			NameTableProvider = Mock.Of<INameTableProvider>(static provider => provider.GetNameTable() == new System.Xml.NameTable()),
			StateMachineValidator = Mock.Of<IStateMachineValidator>(),
			XIncludeOptions = Mock.Of<IXIncludeOptions>(options => options.XIncludeAllowed == xIncludeAllowed)
		};

	private sealed class ReaderGetter : ScxmlReaderStateMachineGetter
	{
		public XmlReader Create() => CreateXmlReader();
	}
}
