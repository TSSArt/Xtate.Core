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

using System.Collections.Specialized;
using System.IO;
using System.Text;
using Xtate.Class;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.ResourceLoaders;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
using Xtate.StateMachine.Validator.Services;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Scxml;

/// <summary>A document in a string is parsed once, unless its result depends on more than its text.</summary>
[TestClass]
public class StateMachineCacheTest
{
	private const string Document = "<scxml xmlns='http://www.w3.org/2005/07/scxml' xmlns:xi='http://www.w3.org/2001/XInclude' version='1.0'><xi:include href='part.xml'/></scxml>";

	private const string DocumentWithoutInclude = "<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'><final id='done'/></scxml>";

	private const string InvalidDocument = "<scxml xmlns='http://www.w3.org/2005/07/scxml' version='2.0' datamodel='null'><state><transition target='nowhere'/></state></scxml>";

	[TestMethod]
	public async Task SameText_IsParsedOnce()
	{
		await using var container = CreateContainer(xIncludeAllowed: false);

		var first = await Load(container, DocumentWithoutInclude, host: "one", SecurityContext.FullAccess);
		var second = await Load(container, new string(DocumentWithoutInclude.ToCharArray()), host: "one", SecurityContext.FullAccess);

		Assert.AreSame(first, second);
	}

	/// <summary>
	///     The errors are only collected while the document is read: the model of an invalid one must not get to the next
	///     state machine.
	/// </summary>
	[TestMethod]
	public async Task InvalidDocument_IsRefusedEveryTime()
	{
		await using var container = CreateContainer(xIncludeAllowed: false);

		var first = await Assert.ThrowsExactlyAsync<StateMachineValidationException>(async () => await BuildModel(container, new ScxmlStringStateMachine(InvalidDocument)));
		var second = await Assert.ThrowsExactlyAsync<StateMachineValidationException>(async () => await BuildModel(container, new ScxmlStringStateMachine(InvalidDocument)));

		foreach (var exception in new[] { first, second })
		{
			Assert.Contains(substring: "Unsupported SCXML version", exception.Message);
			Assert.Contains(substring: "nowhere", exception.Message, message: "the errors of the document and of its model are reported together");
		}
	}

	[TestMethod]
	public async Task SameTextWithXInclude_IncludesTheResourceOfItsOwnLocation()
	{
		await using var container = CreateContainer(xIncludeAllowed: true);

		var first = await Load(container, Document, host: "one", SecurityContext.FullAccess);
		var second = await Load(container, Document, host: "two", SecurityContext.FullAccess);

		Assert.AreEqual(expected: "one", first.States[0].Id?.Value);
		Assert.AreEqual(expected: "two", second.States[0].Id?.Value);
	}

	[TestMethod]
	public async Task SameTextWithXInclude_IsRefusedToASessionThatMayNotLoadTheResource()
	{
		await using var container = CreateContainer(xIncludeAllowed: true);

		await Load(container, Document, host: "one", SecurityContext.FullAccess);

		var exception = await Assert.ThrowsExactlyAsync<XIncludeException>(async () => await Load(container, Document, host: "one", SecurityContext.Restricted));

		Assert.IsInstanceOfType<StateMachineSecurityException>(exception.InnerException);
	}

	private static Container CreateContainer(bool xIncludeAllowed) =>
		Container.Create<StateMachineProcessorModule>(services =>
													  {
														  services.AddConstant(Mock.Of<IXIncludeOptions>(options => options.XIncludeAllowed == xIncludeAllowed && options.MaxNestingLevel == 5));
														  services.AddConstant<IResourceLoaderProvider>(new HostNameLoader());
													  });

	private static async Task<IStateMachine> Load(Container container,
												  string scxml,
												  string host,
												  SecurityContext securityContext)
	{
		var stateMachineClass = new ScxmlStringStateMachine(scxml) { Location = new Uri($"test://{host}/machine.scxml") };
		var scopeFactory = await container.GetRequiredService<IServiceScopeFactory>();

		await using var scope = scopeFactory.CreateScope(services =>
														 {
															 stateMachineClass.AddServices(services);
															 services.AddConstant(securityContext);
														 });

		return await scope.ServiceProvider.GetRequiredService<IStateMachine>();
	}

	/// <summary>Builds the model as a session of a host that collects the errors of a document and reports them together.</summary>
	private static async Task BuildModel(Container container, StateMachineClass stateMachineClass)
	{
		var scopeFactory = await container.GetRequiredService<IServiceScopeFactory>();

		await using var scope = scopeFactory.CreateScope(services =>
														 {
															 stateMachineClass.AddServices(services);
															 services.AddConstant(SecurityContext.Standard);
															 services.AddSharedImplementationSync<DetailedErrorProcessor>(SharedWithin.Scope).For<IErrorProcessor>();
														 });

		await scope.ServiceProvider.GetRequiredService<IInterpreterModel>();
	}

	/// <summary>
	///     Answers with a final state whose id is the host of the address. It counts as a loader that reaches outside the
	///     process.
	/// </summary>
	private sealed class HostNameLoader : IResourceLoaderProvider, IResourceLoader
	{
	#region Interface IResourceLoader

		public ValueTask<Resource> Request(Uri uri, NameValueCollection? headers) =>
			new(new Resource(new MemoryStream(Encoding.UTF8.GetBytes($"<final xmlns='http://www.w3.org/2005/07/scxml' id='{uri.Host}'/>")), contentType: null));

	#endregion

	#region Interface IResourceLoaderProvider

		public ValueTask<IResourceLoader?> TryGetResourceLoader(Uri uri) => new(this);

	#endregion
	}
}
