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
using System.Net;
using System.Text;
using System.Xml;
using Xtate.ResourceLoaders;
using Xtate.Scxml;
using Xtate.Scxml.Services;

namespace Xtate.Core.Test.UnitTests.Scxml;

[TestClass]
public class XIncludeReaderLimitsTest
{
	private const string XIncludeNs = "http://www.w3.org/2001/XInclude";

	private const int RunawayLoads = 200;

	[TestMethod]
	public void DocumentThatIncludesItself_WithoutNestingLimit_IsStopped()
	{
		var resolver = new CountingResolver(static _ => $"<again xmlns:xi='{XIncludeNs}'><xi:include href='self.xml'/></again>", RunawayLoads);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'><xi:include href='self.xml'/></root>", resolver, maxNestingLevel: 0);

		try
		{
			while (reader.Read()) { }
		}
		catch (XIncludeException)
		{
			// Refusing the cycle is what is expected; what is checked is how far the reader went before it.
		}

		Assert.IsLessThan(RunawayLoads, resolver.LoadCount, $"The document was loaded {resolver.LoadCount} times, and the reader had to be stopped by the resolver.");
	}

	[TestMethod]
	[DataRow("<xi:include href='included.xml'></xi:include>")]
	[DataRow("<xi:include href='included.xml'><xi:fallback>fallback</xi:fallback></xi:include>")]
	public void NonEmptyIncludeElement_IncludesTheDocument(string include)
	{
		var resolver = new CountingResolver(static _ => "<included>xml text</included>", RunawayLoads);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'>{include}</root>", resolver, maxNestingLevel: 10);
		var elements = new List<string>();

		while (reader.Read())
		{
			if (reader.NodeType == XmlNodeType.Element)
			{
				elements.Add(reader.LocalName);
			}
		}

		Assert.AreEqual(expected: "root,included", string.Join(separator: ",", elements));
	}

	[TestMethod]
	public void FailureToLoadIncludedDocumentNamesTheUriWithoutUserInfoAndQueryAndKeepsTheCause()
	{
		var resolver = new CountingResolver(static _ => "<included/>", maxLoads: 1);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'><xi:include href='https://user:pass-word@example.test/inc.xml?token=secret-token'/></root>", resolver, maxNestingLevel: 10);

		var failure = Assert.ThrowsExactly<XIncludeException>(() =>
															  {
																  while (reader.Read()) { }
															  });

		Assert.IsInstanceOfType<IOException>(failure.InnerException);
		Assert.Contains(substring: "https://example.test/inc.xml", failure.Message);
		Assert.Contains(substring: "IOException", failure.Message);
		Assert.DoesNotContain(substring: "pass-word", failure.Message);
		Assert.DoesNotContain(substring: "secret-token", failure.Message);
	}

	[TestMethod]
	public void DocumentThatIncludesItself_UnderAnotherXmlBase_IsStopped()
	{
		const string content = $"<again xmlns:xi='{XIncludeNs}' xml:base='https://example.test/sub/'><xi:include href='../self.xml'/></again>";
		var resolver = new CountingResolver(static _ => content, RunawayLoads);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'><xi:include href='self.xml'/></root>", resolver, maxNestingLevel: 0);

		Assert.ThrowsExactly<XIncludeException>(() =>
												{
													while (reader.Read()) { }
												});

		Assert.AreEqual(expected: 1, resolver.LoadCount);
	}

	[TestMethod]
	public void DocumentNamedByXmlBase_IsNotACycle()
	{
		var resolver = new CountingResolver(static _ => "<included/>", RunawayLoads);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}' xml:base='https://example.test/other.xml'><xi:include href='other.xml'/></root>", resolver, maxNestingLevel: 0);
		var elements = new List<string>();

		while (reader.Read())
		{
			if (reader.NodeType == XmlNodeType.Element)
			{
				elements.Add(reader.LocalName);
			}
		}

		Assert.AreEqual(expected: "root,included", string.Join(separator: ",", elements));
	}

	[TestMethod]
	public void ReferenceThatIsNotAUri_IsReportedWithItsPositionAndWithoutItsText()
	{
		var resolver = new CountingResolver(static _ => "<included/>", RunawayLoads);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'><xi:include href='https://user:pass-word@[bad/inc.xml?token=secret-token'/></root>", resolver, maxNestingLevel: 0);

		var failure = Assert.ThrowsExactly<XIncludeException>(() =>
															  {
																  while (reader.Read()) { }
															  });

		Assert.IsNotNull(failure.LineNumber);
		Assert.DoesNotContain(substring: "pass-word", failure.Message);
		Assert.DoesNotContain(substring: "secret-token", failure.Message);
	}

	[TestMethod]
	[DataRow("xml")]
	[DataRow("text")]
	public void NestingLimitStopsTheNextIncludeBeforeResolvingItsContent(string parse)
	{
		var resolver = new CountingResolver(uri => uri.AbsolutePath == "/outer.xml"
													 ? $"<outer xmlns:xi='{XIncludeNs}'><xi:include href='inner.xml' parse='{parse}'/></outer>"
													 : "<inner/>", RunawayLoads);
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'><xi:include href='outer.xml'/></root>", resolver, maxNestingLevel: 1);

		Assert.ThrowsExactly<XIncludeException>(() =>
												{
													while (reader.Read()) { }
												});

		Assert.AreEqual(expected: 1, resolver.LoadCount);
	}

	[TestMethod]
	public void SiblingIncludesCanReuseTheSameDocumentAtTheNestingLimit()
	{
		var resolver = new CountingResolver(static _ => "<item/>", RunawayLoads);
		const string include = "<xi:include href='item.xml'/>";
		using var reader = CreateReader($"<root xmlns:xi='{XIncludeNs}'>{include}{include}</root>", resolver, maxNestingLevel: 1);
		var items = 0;

		while (reader.Read())
		{
			if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "item")
			{
				items++;
			}
		}

		Assert.AreEqual(expected: 2, items);
	}

	private static XIncludeReader CreateReader(string source, XmlResolver resolver, int maxNestingLevel)
	{
		var settings = new XmlReaderSettings { XmlResolver = resolver };
		var innerReader = XmlReader.Create(new StringReader(source), settings, baseUri: "https://example.test/root.xml");

		return new XIncludeReader(innerReader, reader => new XmlBaseReader(reader) { XmlResolver = resolver })
			   {
				   ResourceFactory = static (stream, contentType) => new Resource(stream, contentType),
				   XmlResolver = resolver,
				   XIncludeOptions = new IncludeOptions(maxNestingLevel)
			   };
	}

	private sealed class CountingResolver(Func<Uri, string> content, int maxLoads) : XmlResolver
	{
		public int LoadCount { get; private set; }

		public override ICredentials? Credentials
		{
			set { }
		}

		public override bool SupportsType(Uri absoluteUri, Type? type) => false;

		public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
		{
			if (++LoadCount >= maxLoads)
			{
				throw new IOException("The reader is not going to stop.");
			}

			return new MemoryStream(Encoding.UTF8.GetBytes(content(absoluteUri)));
		}
	}

	private sealed record IncludeOptions(int MaxNestingLevel) : IXIncludeOptions
	{
	#region Interface IXIncludeOptions

		public bool XIncludeAllowed => true;

	#endregion
	}
}
