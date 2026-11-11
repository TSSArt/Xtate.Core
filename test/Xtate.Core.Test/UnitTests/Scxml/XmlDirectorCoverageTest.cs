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

// ReSharper disable MethodHasAsyncOverload

using System.IO;
using System.Xml;
using Xtate.Scxml.Services;

namespace Xtate.Core.Test.UnitTests.Scxml;

[TestClass]
public class XmlDirectorCoverageTest
{
	[TestMethod]
	public async Task UnexpectedTextWhereOnlyElementsAreAllowedIsRejected()
	{
		var director = CreateDirector(xml: "<root required='yes'>unexpected text</root>", useAsync: true);
		await Assert.ThrowsExactlyAsync<XmlException>(async () => await director.PopulateModel());
	}

	[TestMethod]
	public async Task AttributeCallbackClosingTheReaderReportsItsFailure()
	{
		var director = CreateDirector(xml: "<root value='one'><child/></root>", useAsync: true);
		await Assert.ThrowsExactlyAsync<XmlException>(async () => await director.PopulateFailure("attribute-close"));
		CollectionAssert.Contains(director.Errors, Resources.ErrorMessage_FailureAttributeProcessing);
	}

	[TestMethod]
	public async Task PopulateAppliesPoliciesAndReportsStructuralErrors()
	{
		const string xml =
			"<root xmlns:p='urn:test' required='yes' optional='value'>" +
			"<optional/><single/><multiple/><multiple/><unknown/>" +
			"</root>";
		var director = CreateDirector(xml, useAsync: true);
		var model = await director.PopulateModel();

		Assert.AreEqual(expected: "yes", model.Required);
		Assert.AreEqual(expected: "value", model.Optional);
		CollectionAssert.AreEqual(new[] { "optional", "single", "multiple", "multiple" }, model.Elements);
		CollectionAssert.Contains(director.Namespaces, element: "p");
		Assert.IsNotEmpty(director.Errors);
	}

	[TestMethod]
	public async Task PopulateReportsMissingRequiredMembersAndCapturesRawContent()
	{
		var invalid = CreateDirector(xml: "<wrong><unknown/></wrong>", useAsync: true);
		_ = await invalid.PopulateModel();

		Assert.IsGreaterThanOrEqualTo(lowerBound: 2, invalid.Errors.Count);

		var raw = CreateDirector(xml: "<raw><child>text</child></raw>", useAsync: true);
		var model = await raw.PopulateRaw();

		StringAssert.Contains(model.RawContent, substring: "<child>text</child>");

		var unknown = CreateDirector(xml: "<unknown-root><custom/></unknown-root>", useAsync: true);
		var unknownModel = await unknown.PopulateUnknown();
		CollectionAssert.AreEqual(new[] { "custom" }, unknownModel.Elements);
	}

	[TestMethod]
	public async Task ReaderHelpersUseSyncAndAsyncReaderOperations()
	{
		var syncSkip = CreateDirector(xml: "<root><skip><child/></skip><after/></root>", useAsync: false);
		syncSkip.MoveToFirstElement();
		syncSkip.MoveToFirstElement();
		await syncSkip.SkipCurrent();
		Assert.AreEqual(expected: "after", syncSkip.Name);

		var syncOuter = CreateDirector(xml: "<outer><child/></outer>", useAsync: false);
		syncOuter.MoveToFirstElement();
		StringAssert.Contains(await syncOuter.ReadOuter(), substring: "<outer>");

		var asyncOuter = CreateDirector(xml: "<outer><child/></outer>", useAsync: true);
		await asyncOuter.MoveToFirstElementAsync();
		StringAssert.Contains(await asyncOuter.ReadOuter(), substring: "<outer>");
		Assert.AreEqual(expected: 11, CoverageDirector.SysZeroToManyFound);
		Assert.AreEqual(expected: 14, CoverageDirector.SysOneToManyFound);
	}

	[TestMethod]
	[DataRow("raw")]
	[DataRow("attribute")]
	[DataRow("element")]
	public async Task PolicyCallbackFailuresAreReported(string kind)
	{
		var director = CreateDirector(xml: "<root value='one'><child/></root>", useAsync: true);
		await director.PopulateFailure(kind);
		var expected = kind switch
					   {
						   "raw"       => Resources.ErrorMessage_FailureContentProcessing,
						   "attribute" => Resources.ErrorMessage_FailureAttributeProcessing,
						   _           => Resources.ErrorMessage_FailureElementProcessing
					   };
		CollectionAssert.Contains(director.Errors, expected);
	}

	[TestMethod]
	public async Task PopulationAtEndOfInputReturnsTheUnchangedModel()
	{
		var director = CreateDirector(xml: "<root/>", useAsync: true);
		await director.PopulateRaw();
		var result = await director.PopulateModel();
		Assert.IsNull(result.Required);
		Assert.IsEmpty(result.Elements);
	}

	[TestMethod]
	[DataRow("duplicate")]
	[DataRow("raw-after-single")]
	[DataRow("single-after-raw")]
	public void IncompatibleRawContentAndElementPoliciesAreRejected(string kind) => Assert.ThrowsExactly<ArgumentException>(() => CoverageDirector.BuildInvalidPolicy(kind));

	[TestMethod]
	[DataRow("raw-after-element")]
	[DataRow("element-after-raw")]
	public void IncompatibleOptionalElementAndRawContentPoliciesAreRejected(string kind) => Assert.ThrowsExactly<ArgumentException>(() => CoverageDirector.BuildInvalidPolicy(kind));

	private static CoverageDirector CreateDirector(string xml, bool useAsync)
	{
		var settings = new XmlReaderSettings { Async = useAsync };

		return new CoverageDirector(XmlReader.Create(new StringReader(xml), settings));
	}

	private sealed class CoverageDirector : XmlDirector<CoverageDirector>
	{
		private static readonly Policy<Model> ModelPolicy = BuildPolicy<Model>(builder =>
																			   {
																				   builder.IgnoreUnknownElements(false)
																						  .ValidateElementName("root")
																						  .RequiredAttribute(
																							  string.Empty, name: "required", static (director, model) => model.Required = director.AttributeValue)
																						  .OptionalAttribute(
																							  string.Empty, name: "optional", static (director, model) => model.Optional = director.AttributeValue)
																						  .OptionalElement(name: "optional", VisitElement)
																						  .SingleElement(name: "single", VisitElement)
																						  .MultipleElements(name: "multiple", VisitElement)
																						  .IgnoreUnknownElements()
																						  .DenyUnknownElements();
																			   });

		private static readonly Policy<Model> RawPolicy = BuildPolicy<Model>(builder =>
																				 builder.ValidateElementName("raw")
																						.RawContent(static (director, model) => model.RawContent = director.RawContent)
																						.DenyUnknownElements());

		private static readonly Policy<Model> UnknownPolicy = BuildPolicy<Model>(builder =>
																					 builder.ValidateElementName("unknown-root")
																							.UnknownElement(VisitElement)
																							.DenyUnknownElements());

		private readonly XmlReader _reader;

		public CoverageDirector(XmlReader reader) : base(reader)
		{
			_reader = reader;
			Infra.NotNull(reader.NameTable);
			ModelPolicy.FillNameTable(reader.NameTable);
			RawPolicy.FillNameTable(reader.NameTable);
		}

		public List<string> Errors { get; } = [];

		public List<string> Namespaces { get; } = [];

		public string Name => CurrentName;

		public static int SysZeroToManyFound => (int)ElementType.SysZeroToManyFound;

		public static int SysOneToManyFound => (int)ElementType.SysOneToManyFound;

		public ValueTask<Model> PopulateModel() => Populate(new Model(), ModelPolicy);

		public ValueTask<Model> PopulateRaw() => Populate(new Model(), RawPolicy);

		public ValueTask<Model> PopulateUnknown() => Populate(new Model(), UnknownPolicy);

		public ValueTask<Model> PopulateFailure(string kind)
		{
			var policy = BuildPolicy<Model>(builder =>
											{
												if (kind == "raw")
												{
													builder.RawContent((_, _) => throw new InvalidOperationException("raw content failed"));
												}
												else if (kind == "attribute" || kind == "attribute-close")
												{
													builder.OptionalAttribute(
														name: "value", (director, _) =>
																	   {
																		   if (kind == "attribute-close") director._reader.Close();

																		   throw new InvalidOperationException("attribute failed");
																	   });
												}
												else
												{
													builder.OptionalElement(
														name: "child", (director, _) =>
																	   {
																		   director._reader.Close();

																		   throw new InvalidOperationException("child failed");
																	   });
												}
											});
			policy.FillNameTable(_reader.NameTable!);

			return Populate(new Model(), policy);
		}

		public static void BuildInvalidPolicy(string kind) =>
			BuildPolicy<Model>(builder =>
							   {
								   switch (kind)
								   {
									   case "duplicate":         builder.RawContent((_, _) => { }).RawContent((_, _) => { }); break;
									   case "raw-after-element": builder.OptionalElement(name: "child", VisitElement).RawContent((_, _) => { }); break;
									   case "element-after-raw": builder.RawContent((_, _) => { }).OptionalElement(name: "child", VisitElement); break;
									   case "raw-after-single":  builder.SingleElement(name: "child", VisitElement).RawContent((_, _) => { }); break;
									   case "single-after-raw":  builder.RawContent((_, _) => { }).SingleElement(name: "child", VisitElement); break;
								   }
							   });

		public ValueTask SkipCurrent() => Skip();

		public ValueTask<string> ReadOuter() => ReadOuterXml();

		public void MoveToFirstElement()
		{
			while (_reader.Read() && _reader.NodeType != XmlNodeType.Element) { }
		}

		public async ValueTask MoveToFirstElementAsync()
		{
			while (await _reader.ReadAsync() && _reader.NodeType != XmlNodeType.Element) { }
		}

		protected override void NamespaceAttribute(string prefix)
		{
			base.NamespaceAttribute(prefix);
			Namespaces.Add(prefix);
		}

		protected override void OnError(string message, Exception? exception) => Errors.Add(message);

		private static async ValueTask VisitElement(CoverageDirector director, Model model)
		{
			model.Elements.Add(director.CurrentName);
			await director.Skip();
		}
	}

	private sealed class Model
	{
		public string? Required { get; set; }

		public string? Optional { get; set; }

		public string? RawContent { get; set; }

		public List<string> Elements { get; } = [];
	}
}
