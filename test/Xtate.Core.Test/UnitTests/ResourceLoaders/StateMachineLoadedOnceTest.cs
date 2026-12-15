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

using System.Collections.Specialized;
using System.IO;
using System.Text;
using System.Threading;
using Xtate.Class;
using Xtate.Core.Test.DevTests;
using Xtate.IoC;
using Xtate.Logging.Provider;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.ResourceLoaders;
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.ResourceLoaders;

/// <summary>The state machine is shared within its scope: its definition is loaded once, however fast the loader answers.</summary>
[TestClass]
public class StateMachineLoadedOnceTest
{
	private const int ResourceLoadedEventId = 16001;

	private const int StateEnteredEventId = 11007;

	[TestMethod]
	public async Task StateMachineFromALocation_IsLoadedOnce()
	{
		var loader = new CountingLoader();

		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(new RecordingLog());
																					  services.AddConstant<IResourceLoaderProvider>(loader);
																				  });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new LocationStateMachine("counted://machine/definition.scxml"), SecurityContext.Standard);

		Assert.AreEqual(expected: 1, loader.Requests);
	}

	/// <summary>The reader of the document writes a record too, when the document declares XInclude and it is not allowed.</summary>
	[TestMethod]
	public async Task StateMachineFromAString_ThatDeclaresXInclude_IsLoadedOnce()
	{
		var stateMachine = new CountingStateMachine();

		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogProvider>(new RecordingLog()));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(stateMachine, SecurityContext.Standard);

		Assert.AreEqual(expected: 1, stateMachine.Reads);
	}

	[TestMethod]
	[Ignore("InterpreterDebugLogEnricher and InterpreterVerboseLogEnricher are switched off in StateMachineInterpreterModule: no record has StateMachineName or DataModel.")]
	public async Task RecordsHaveTheNameOfTheStateMachine_OnceItIsLoaded()
	{
		var log = new RecordingLog();

		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(log);
																					  services.AddConstant<IResourceLoaderProvider>(new CountingLoader());
																				  });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new LocationStateMachine("counted://machine/definition.scxml"), SecurityContext.Standard);

		Assert.DoesNotContain(static p => p.Name == "StateMachineName", log.Single(ResourceLoadedEventId).Parameters);
		Assert.AreEqual(expected: "counted", log.Single(StateEnteredEventId).Parameters.Single(static p => p.Name == "StateMachineName").Value);
		Assert.Contains(static p => p.Name == "DataModel", log.Single(StateEnteredEventId).Parameters);
	}

	/// <summary>The records of an invoked service do not ask for the state machine that invokes it either.</summary>
	[TestMethod]
	public async Task StateMachineWithAnInvoke_IsLoadedOnce()
	{
		const string machine = """
							   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0">
							     <state id="parent">
							       <invoke type="scxml">
							         <content>
							           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0"><final id="child"/></scxml>
							         </content>
							       </invoke>
							       <transition event="done.invoke" target="done"/>
							     </state>
							     <final id="done"/>
							   </scxml>
							   """;
		var loader = new CountingLoader(machine);

		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(new RecordingLog());
																					  services.AddConstant<IResourceLoaderProvider>(loader);
																				  });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new LocationStateMachine("counted://machine/definition.scxml"), SecurityContext.Standard);

		Assert.AreEqual(expected: 1, loader.Requests);
	}

	/// <summary>A second model opens the stored definition while the first one still has it open: a file storage fails then.</summary>
	[TestMethod]
	public async Task ModelOfAPersistedStateMachine_IsBuiltOnce()
	{
		var storage = new CountingStorage();

		await using var container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																									 {
																										 services.AddConstant<ILogProvider>(new RecordingLog());
																										 services.AddConstant<IResourceLoaderProvider>(new CountingLoader());
																										 services.AddConstant<IStorageProvider>(storage);
																										 services.AddConstant(
																											 Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState));
																									 });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new LocationStateMachine("counted://machine/definition.scxml"), SecurityContext.Standard);

		Assert.AreEqual(expected: 1, storage.DefinitionOpens);
	}

	private sealed class CountingStorage : IStorageProvider
	{
		private readonly IStorageProvider _inner = new StateMachinePersistenceTest.TestStorage();

		private int _definitionOpens;

		public int DefinitionOpens => _definitionOpens;

	#region Interface IStorageProvider

		public ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string key)
		{
			if (key == "smd")
			{
				Interlocked.Increment(ref _definitionOpens);
			}

			return _inner.GetTransactionalStorage(partition, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string key) => _inner.RemoveTransactionalStorage(partition, key);

		public ValueTask RemoveAllTransactionalStorage(string? partition) => _inner.RemoveAllTransactionalStorage(partition);

	#endregion
	}

	private sealed class CountingStateMachine : ScxmlStateMachine
	{
		private const string Machine = """<scxml xmlns="http://www.w3.org/2005/07/scxml" xmlns:xi="http://www.w3.org/2001/XInclude" version="1.0"><final id="done"/></scxml>""";

		private int _reads;

		public int Reads => _reads;

		// A repeated load fails: if it did not, it would end in a stack overflow.
		protected override TextReader CreateTextReader() =>
			Interlocked.Increment(ref _reads) == 1 ? new StringReader(Machine) : throw new InvalidOperationException("The document is read again.");
	}

	private sealed class CountingLoader(string machine = CountingLoader.Machine) : IResourceLoaderProvider, IInProcessResourceLoader
	{
		private const string Machine = """<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" name="counted"><final id="done"/></scxml>""";

		private int _requests;

		public int Requests => _requests;

	#region Interface IResourceLoader

		public async ValueTask<Resource> Request(Uri uri, NameValueCollection? headers)
		{
			// Only the first request completes at once: if every one did, the repeated load would end in a stack overflow.
			if (Interlocked.Increment(ref _requests) > 1)
			{
				await Task.Yield();
			}

			return new Resource(new MemoryStream(Encoding.UTF8.GetBytes(machine)), contentType: null);
		}

	#endregion

	#region Interface IResourceLoaderProvider

		public ValueTask<IResourceLoader?> TryGetResourceLoader(Uri uri) => new(uri.Scheme == "counted" ? this : null);

	#endregion
	}
}
