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
using System.Diagnostics;
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Security;
using Xtate.TaskMonitor;

namespace Xtate.ResourceLoaders.Services;

[InstantiatedByIoC]
public class ResourceLoaderService : IResourceLoader
{
	private const int RequestEventId = 16001;

	public required ILogger<ResourceLoaderService> Logger { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	public required IAsyncEnumerable<IResourceLoaderProvider> ResourceLoaderProviders { private get; [SetByIoC] init; }

	public required IStateMachineLocation? StateMachineLocation { private get; [SetByIoC] init; }

	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

#region Interface IResourceLoader

	public virtual async ValueTask<Resource> Request(Uri uri, NameValueCollection? headers = null)
	{
		if (StateMachineLocation?.Location is { } baseUri)
		{
			uri = new Uri(baseUri, uri);
		}

		await foreach (var resourceLoaderProvider in ResourceLoaderProviders.ConfigureAwait(false))
		{
			if (await resourceLoaderProvider.TryGetResourceLoader(uri).ConfigureAwait(false) is { } resourceLoader)
			{
				// A loader is taken to reach outside the process unless it says otherwise.
				if (resourceLoader is not IInProcessResourceLoader)
				{
					SecurityContext.Demand(SecurityPermissions.LoadExternalResources);
				}

				var stopwatch = Stopwatch.StartNew();
				var resource = await resourceLoader.Request(uri, headers).ConfigureAwait(false);

				// A failure goes to the caller, which logs it. Not the request headers.
				// The record is not awaited: the state machine itself is loaded here, and the enrichers of the interpreter wait for that state machine.
				Logger.Write(
						  Level.Debug,
						  RequestEventId,
						  $@"Resource is loaded. Uri: [{uri.ToLogString():@uri}], Loader: [{resourceLoader.GetType().Name:@loader}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
					  .Forget(TaskMonitor);

				return resource;
			}
		}

		throw new ProcessorException(Res.Format(Resources.Exception_CannotFindResourceLoaderToLoadExternalResource, uri.ToLogString()));
	}

#endregion
}
