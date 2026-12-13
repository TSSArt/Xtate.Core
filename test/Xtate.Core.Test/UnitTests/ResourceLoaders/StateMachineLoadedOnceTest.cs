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
using Xtate.IoC;
using Xtate.Logging.Provider;
using Xtate.ResourceLoaders;
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.UnitTests.ResourceLoaders;

/// <summary>The state machine is shared within its scope: its definition is loaded once, however fast the loader answers.</summary>
[TestClass]
public class StateMachineLoadedOnceTest
{
	[TestMethod]
	[Ignore(
		"ResourceLoaderService.Request writes its record while the state machine is being loaded: when the load has not left the thread, the log enrichers ask for that state machine and it is loaded again")]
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

	private sealed class CountingLoader : IResourceLoaderProvider, IInProcessResourceLoader
	{
		private const string Machine = """<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0"><final id="done"/></scxml>""";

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

			return new Resource(new MemoryStream(Encoding.UTF8.GetBytes(Machine)), contentType: null);
		}

	#endregion

	#region Interface IResourceLoaderProvider

		public ValueTask<IResourceLoader?> TryGetResourceLoader(Uri uri) => new(uri.Scheme == "counted" ? this : null);

	#endregion
	}
}
