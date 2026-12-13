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
	[Ignore("XIncludeReader.EnsureNestingLevel: MaxNestingLevel of 0 means no limit and there is no check for a cycle, so a document that includes itself is loaded without end")]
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
	[Ignore("XIncludeReader.IsIncludeElement: only an empty xi:include element is processed, so a non-empty one is passed on as it is and the document is not included")]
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

		Assert.AreEqual(expected: "root,included", string.Join(",", elements));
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
