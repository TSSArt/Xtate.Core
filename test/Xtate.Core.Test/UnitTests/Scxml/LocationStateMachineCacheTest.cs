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
using System.Threading;
using Xtate.Class;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.ResourceLoaders;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
using Xtate.StateMachine.Validator.Services;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.Scxml;

/// <summary>
///     An embedded document is loaded once for the state machines that have the same permissions, any other one every
///     time.
/// </summary>
[TestClass]
public class LocationStateMachineCacheTest
{
	private const int CachedDocumentUsedEventId = 16502;

	private readonly CountingLoader _loader = new();

	private readonly RecordingLog _log = new();

	[TestMethod]
	public async Task SameLocation_IsLoadedOnce()
	{
		await using var container = CreateContainer();

		var first = await Load(container, location: "res://one/machine.scxml", SecurityContext.Standard);

		Assert.IsFalse(_log.Has(CachedDocumentUsedEventId));

		var second = await Load(container, location: "res://one/machine.scxml", SecurityContext.Standard);

		Assert.AreSame(first, second);
		Assert.AreEqual(expected: 1, _loader.Requests);
		Assert.AreEqual(Level.Debug, _log.Single(CachedDocumentUsedEventId).Level);
	}

	/// <summary>
	///     The errors are only collected while the document is read: the model of an invalid one must not get to the next
	///     state machine.
	/// </summary>
	[TestMethod]
	public async Task InvalidDocument_IsRefusedEveryTime()
	{
		await using var container = CreateContainer();

		var first = await Assert.ThrowsExactlyAsync<StateMachineValidationException>(async () => await BuildModel(container, new LocationStateMachine("res://invalid/machine.scxml")));
		var second = await Assert.ThrowsExactlyAsync<StateMachineValidationException>(async () => await BuildModel(container, new LocationStateMachine("res://invalid/machine.scxml")));

		Assert.Contains(substring: "Unsupported SCXML version", first.ToString());
		Assert.Contains(substring: "Unsupported SCXML version", second.ToString());
	}

	[TestMethod]
	public async Task OtherLocation_HasItsOwnDocument()
	{
		await using var container = CreateContainer();

		await Load(container, location: "res://one/machine.scxml", SecurityContext.Standard);
		var second = await Load(container, location: "res://two/machine.scxml", SecurityContext.Standard);

		Assert.AreEqual(expected: "two", second.Name);
	}

	/// <summary>
	///     The loader of the test needs a permission: a document that is in the cache already must not come around its
	///     check.
	/// </summary>
	[TestMethod]
	public async Task CachedDocument_IsRefusedToAStateMachineThatMayNotLoadIt()
	{
		await using var container = CreateContainer();

		await Load(container, location: "res://one/machine.scxml", SecurityContext.Standard);

		await Assert.ThrowsExactlyAsync<StateMachineSecurityException>(async () => await Load(container, location: "res://one/machine.scxml", SecurityContext.Restricted));
	}

	/// <summary>The document behind such an address can change: a state machine that starts later runs the new one.</summary>
	[TestMethod]
	[DataRow("file://one/machine.scxml")]
	[DataRow("https://one/machine.scxml")]
	[DataRow("xtx-definition://one/1/machine.scxml")]
	public async Task DocumentThatMayChange_IsLoadedEveryTime(string location)
	{
		await using var container = CreateContainer();

		await Load(container, location, SecurityContext.Standard);
		await Load(container, location, SecurityContext.Standard);

		Assert.AreEqual(expected: 2, _loader.Requests);
	}

	[TestMethod]
	public async Task DocumentThatMayIncludeOthers_IsLoadedEveryTime()
	{
		await using var container = CreateContainer(xIncludeAllowed: true);

		await Load(container, location: "res://one/machine.scxml", SecurityContext.Standard);
		await Load(container, location: "res://one/machine.scxml", SecurityContext.Standard);

		Assert.AreEqual(expected: 2, _loader.Requests);
	}

	private Container CreateContainer(bool xIncludeAllowed = false) =>
		Container.Create(services =>
						 {
							 // Before the module: the first loader that takes an address gets it.
							 services.AddConstant<IResourceLoaderProvider>(_loader);
							 services.AddModule<StateMachineProcessorModule>();
							 services.AddConstant<ILogProvider>(_log);
							 services.AddConstant(Mock.Of<IXIncludeOptions>(options => options.XIncludeAllowed == xIncludeAllowed && options.MaxNestingLevel == 5));
						 });

	private static async Task<IStateMachine> Load(Container container, string location, SecurityContext securityContext)
	{
		var stateMachineClass = new LocationStateMachine(location);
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
	///     Answers with a document that has the host of the address as its name; the one of the host <c>invalid</c> has a
	///     wrong version. It counts as a loader that reaches outside the process.
	/// </summary>
	private sealed class CountingLoader : IResourceLoaderProvider, IResourceLoader
	{
		private int _requests;

		public int Requests => _requests;

	#region Interface IResourceLoader

		public ValueTask<Resource> Request(Uri uri, NameValueCollection? headers)
		{
			Interlocked.Increment(ref _requests);

			var version = uri.Host == "invalid" ? "2.0" : "1.0";
			var document = $"<scxml xmlns='http://www.w3.org/2005/07/scxml' version='{version}' datamodel='null' name='{uri.Host}'><final id='done'/></scxml>";

			return new ValueTask<Resource>(new Resource(new MemoryStream(Encoding.UTF8.GetBytes(document)), contentType: null));
		}

	#endregion

	#region Interface IResourceLoaderProvider

		public ValueTask<IResourceLoader?> TryGetResourceLoader(Uri uri) => new(this);

	#endregion
	}
}
