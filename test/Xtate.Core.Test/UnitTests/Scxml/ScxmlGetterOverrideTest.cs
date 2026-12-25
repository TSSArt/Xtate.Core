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
using System.Text;
using System.Xml;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.NameTable;
using Xtate.Scxml;
using Xtate.Scxml.DependencyInjection;
using Xtate.Scxml.Services;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;

namespace Xtate.Core.Test.UnitTests.Scxml;

/// <summary>
///     A derived getter changes how the document is read: its reader, the settings of the reader and the context of
///     the parser.
/// </summary>
[TestClass]
public class ScxmlGetterOverrideTest
{
	private const string ScxmlNamespace = "http://www.w3.org/2005/07/scxml";

	private const string Document = "<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><final id='original'/></scxml>";

	private const string OtherDocument = "<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><final id='other'/></scxml>";

	private const string DocumentWithoutNamespace = "<scxml version='1.0'><final id='original'/></scxml>";

	[TestMethod]
	public async Task ReaderGetter_ReadsTheDocumentOfItsOwnReader()
	{
		await using var container = Container.Create<ScxmlModule>();

		Assert.AreEqual(expected: "original", FirstState(await (await CreateReaderGetter(container, Document, new Changes())).GetStateMachine()));
		Assert.AreEqual(expected: "other", FirstState(await (await CreateReaderGetter(container, Document, new Changes { Document = OtherDocument })).GetStateMachine()));
	}

	[TestMethod]
	public async Task LocationGetter_ReadsTheDocumentOfItsOwnReader()
	{
		await using var container = Container.Create<ScxmlModule>();

		Assert.AreEqual(expected: "original", FirstState(await (await CreateLocationGetter(container, Document, new Changes())).GetStateMachine()));
		Assert.AreEqual(expected: "other", FirstState(await (await CreateLocationGetter(container, Document, new Changes { Document = OtherDocument })).GetStateMachine()));
	}

	[TestMethod]
	public async Task ReaderGetter_ReadsWithItsOwnSettings()
	{
		await using var container = Container.Create<ScxmlModule>();
		var getter = await CreateReaderGetter(container, Document, new Changes { MaxCharacters = 10 });

		AssertLimitExceeded(await Assert.ThrowsAsync<Exception>(async () => await getter.GetStateMachine()));
	}

	[TestMethod]
	public async Task LocationGetter_ReadsWithItsOwnSettings()
	{
		await using var container = Container.Create<ScxmlModule>();
		var getter = await CreateLocationGetter(container, Document, new Changes { MaxCharacters = 10 });

		AssertLimitExceeded(await Assert.ThrowsAsync<Exception>(async () => await getter.GetStateMachine()));
	}

	/// <summary>The context gives the document the namespace it does not declare; without it the document is not SCXML.</summary>
	[TestMethod]
	public async Task ReaderGetter_ParsesInItsOwnContext()
	{
		await using var container = Container.Create<ScxmlModule>();
		var unchanged = await CreateReaderGetter(container, DocumentWithoutNamespace, new Changes());
		var changed = await CreateReaderGetter(container, DocumentWithoutNamespace, new Changes { DefaultNamespace = ScxmlNamespace });

		await Assert.ThrowsExactlyAsync<StateMachineValidationException>(async () => await unchanged.GetStateMachine());
		Assert.AreEqual(expected: "original", FirstState(await changed.GetStateMachine()));
	}

	/// <inheritdoc cref="ReaderGetter_ParsesInItsOwnContext" />
	[TestMethod]
	public async Task LocationGetter_ParsesInItsOwnContext()
	{
		await using var container = Container.Create<ScxmlModule>();
		var unchanged = await CreateLocationGetter(container, DocumentWithoutNamespace, new Changes());
		var changed = await CreateLocationGetter(container, DocumentWithoutNamespace, new Changes { DefaultNamespace = ScxmlNamespace });

		await Assert.ThrowsExactlyAsync<StateMachineValidationException>(async () => await unchanged.GetStateMachine());
		Assert.AreEqual(expected: "original", FirstState(await changed.GetStateMachine()));
	}

	private static string? FirstState(IStateMachine stateMachine) => stateMachine.States[0].Id?.Value;

	private static void AssertLimitExceeded(Exception exception) => Assert.Contains(nameof(XmlReaderSettings.MaxCharactersInDocument), exception.ToString());

	private static async Task<ReaderGetter> CreateReaderGetter(Container container, string document, Changes changes) =>
		new(changes)
		{
			ScxmlDeserializer = await container.GetRequiredService<IScxmlDeserializer>(),
			ScxmlStateMachine = Mock.Of<IScxmlStateMachine>(stateMachine => stateMachine.CreateTextReader() == new StringReader(document)),
			XmlResolver = new DocumentResolver(document),
			StateMachineLocation = null,
			NameTableProvider = await container.GetRequiredService<INameTableProvider>(),
			StateMachineValidator = Mock.Of<IStateMachineValidator>(),
			XIncludeOptions = null
		};

	private static async Task<LocationGetter> CreateLocationGetter(Container container, string document, Changes changes) =>
		new(changes)
		{
			ScxmlDeserializer = await container.GetRequiredService<IScxmlDeserializer>(),
			XmlResolver = new DocumentResolver(document),
			StateMachineLocation = Mock.Of<IStateMachineLocation>(static location => location.Location == new Uri("test://host/machine.scxml")),
			NameTableProvider = await container.GetRequiredService<INameTableProvider>(),
			StateMachineValidator = Mock.Of<IStateMachineValidator>()
		};

	/// <summary>What a derived getter changes; by default nothing.</summary>
	private sealed class Changes
	{
		public string? Document { get; init; }

		/// <summary>Zero is no limit, as in <see cref="XmlReaderSettings" />.</summary>
		public long MaxCharacters { get; init; }

		public string? DefaultNamespace { get; init; }

		public XmlReader? CreateReader() => Document is { } document ? XmlReader.Create(new StringReader(document), new XmlReaderSettings { Async = true }) : null;

		public XmlReaderSettings Apply(XmlReaderSettings settings)
		{
			settings.MaxCharactersInDocument = MaxCharacters;

			return settings;
		}

		public XmlParserContext Apply(XmlParserContext context)
		{
			if (DefaultNamespace is { } defaultNamespace)
			{
				context.NamespaceManager!.AddNamespace(string.Empty, defaultNamespace);
			}

			return context;
		}
	}

	private sealed class ReaderGetter(Changes changes) : ScxmlReaderStateMachineGetter
	{
		protected override XmlReader CreateXmlReader() => changes.CreateReader() ?? base.CreateXmlReader();

		protected override XmlReaderSettings GetXmlReaderSettings() => changes.Apply(base.GetXmlReaderSettings());

		protected override XmlParserContext GetXmlParserContext() => changes.Apply(base.GetXmlParserContext());
	}

	private sealed class LocationGetter(Changes changes) : ScxmlLocationStateMachineGetter
	{
		protected override XmlReader CreateXmlReader() => changes.CreateReader() ?? base.CreateXmlReader();

		protected override XmlReaderSettings GetXmlReaderSettings() => changes.Apply(base.GetXmlReaderSettings());

		protected override XmlParserContext GetXmlParserContext() => changes.Apply(base.GetXmlParserContext());
	}

	/// <summary>Answers every address with the document.</summary>
	private sealed class DocumentResolver(string document) : XmlResolver
	{
		public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) => new MemoryStream(Encoding.UTF8.GetBytes(document));

		public override Task<object> GetEntityAsync(Uri absoluteUri, string? role, Type? ofObjectToReturn) => Task.FromResult(GetEntity(absoluteUri, role, ofObjectToReturn));
	}
}
