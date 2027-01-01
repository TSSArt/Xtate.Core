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
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options;
using Xtate.IoC.Options.DependencyInjection;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;

namespace Xtate;

/// <summary>
///     Composes an application: a host of state machines, and what the program adds. The data models <c>null</c>,
///     <c>runtime</c> and <c>xpath</c> are there; another one, such as ECMAScript, is added with the module of its
///     package.
/// </summary>
public class XtateApplicationBuilder
{
	private const int ConfigurationEventId = 14801;

	private const int MemoryPersistenceEventId = 14802;

	private const int XIncludeAllowedEventId = 14803;

	private const int IgnoreUnhandledErrorsEventId = 14804;

	private readonly ServiceCollection _services = [];

	public XtateApplicationBuilder()
	{
		_services.AddModule<XtateApplicationModule>();
		_services.AddSharedImplementation<XtateApplicationOptionsProvider>(SharedWithin.Container)
				 .For<IConfigureOptions<StateMachineOptions.StateMachineOptions>>()
				 .For<IFileStorageOptions>();
	}

	public XtateApplicationBuilder AddServices(Action<IServiceCollection> addServices)
	{
		addServices(_services);

		return this;
	}

	public XtateApplicationBuilder AddModule<TModule>() where TModule : IModule, new()
	{
		_services.AddModule<TModule>();

		return this;
	}

	public XtateApplicationBuilder Configure<TOptions>(Action<TOptions> setOptions)
	{
		_services.Configure(setOptions);

		return this;
	}

	/// <summary>
	///     Builds the application in one provider: the services the options require are registered next to the others, so
	///     every service, also one shared within the container, sees them. The provider belongs to the application.
	/// </summary>
	public async ValueTask<XtateApplication> Start()
	{
		var xtateApplicationOptions = await GetXtateApplicationOptions().ConfigureAwait(false);

		ServiceCollection services = [.. _services];

		if (xtateApplicationOptions.PersistenceLevel != PersistenceLevel.None)
		{
			if (xtateApplicationOptions.SuspendOnIdleTimeout == Timeout.InfiniteTimeSpan)
			{
				services.AddModule<PersistenceModule>();
			}
			else
			{
				services.AddModule<OnDemandPersistenceModule>();
			}

			if (xtateApplicationOptions.PersistenceDirectory is not null)
			{
				services.AddImplementation<FileStorageProvider>().For<IStorageProvider>();
			}
		}

		var serviceProvider = services.BuildProvider();

		try
		{
			await LogConfiguration(serviceProvider, xtateApplicationOptions, _services.IsRegistered<IStorageProvider>()).ConfigureAwait(false);

			return await serviceProvider.GetRequiredService<XtateApplication>().ConfigureAwait(false);
		}
		catch
		{
			await Disposer.DisposeAsync(serviceProvider).ConfigureAwait(false);

			throw;
		}
	}

	private static async ValueTask LogConfiguration(IServiceProvider serviceProvider, XtateApplicationOptions options, bool hasStorageProvider)
	{
		var logger = await serviceProvider.GetRequiredService<ILogger<XtateApplicationBuilder>>().ConfigureAwait(false);

		// The directory as the file storage resolves it: against the directory of the application, not the current one.
		var persistenceDirectory = options.PersistenceDirectory is { } directory ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, directory)) : null;

		await logger.Write(
						Level.Info,
						ConfigurationEventId,
						$@"Xtate application is configured. PersistenceLevel: [{options.PersistenceLevel:@persistenceLevel}], PersistenceDirectory: [{persistenceDirectory:@persistenceDirectory}], UnhandledErrorBehaviour: [{options.UnhandledErrorBehaviour:@unhandledErrorBehaviour}], DestroyOnIdleTimeout: [{options.DestroyOnIdleTimeout:@destroyOnIdleTimeout}], SuspendOnIdleTimeout: [{options.SuspendOnIdleTimeout:@suspendOnIdleTimeout}], XIncludeAllowed: [{options.XIncludeAllowed:@xIncludeAllowed}]")
					.ConfigureAwait(false);

		if (options.PersistenceLevel != PersistenceLevel.None && options.PersistenceDirectory is null && !hasStorageProvider)
		{
			await logger.Write(
							Level.Warning, MemoryPersistenceEventId,
							$@"Persistence is on without PersistenceDirectory, so the state is kept in memory and does not survive the process. PersistenceLevel: [{options.PersistenceLevel:@persistenceLevel}]")
						.ConfigureAwait(false);
		}

		if (options.XIncludeAllowed)
		{
			await logger.Write(
							Level.Warning, XIncludeAllowedEventId,
							$@"XInclude is allowed: a document may include other documents. MaxNestingLevel: [{options.XIncludeMaxNestingLevel:@maxNestingLevel}]")
						.ConfigureAwait(false);
		}

		if (options.UnhandledErrorBehaviour == UnhandledErrorBehaviour.IgnoreError)
		{
			await logger.Write(Level.Warning, IgnoreUnhandledErrorsEventId, message: @"Unhandled errors are ignored: a state machine goes on after an error that no transition handles.")
						.ConfigureAwait(false);
		}
	}

	/// <summary>
	///     Reads the options in a provider of its own: they decide which services the provider of the application gets.
	/// </summary>
	private async ValueTask<XtateApplicationOptions> GetXtateApplicationOptions()
	{
		var serviceProvider = _services.BuildProvider();

		try
		{
			var xtateApplicationOptions = serviceProvider.GetServiceSync<XtateApplicationOptions>() ?? new XtateApplicationOptions();

			var configureOptionsEnumerable = serviceProvider.GetServicesSync<IConfigureOptions<XtateApplicationOptions>>();

			foreach (var configureOptions in configureOptionsEnumerable)
			{
				await configureOptions.Configure(xtateApplicationOptions).ConfigureAwait(false);
			}

			return xtateApplicationOptions;
		}
		finally
		{
			await Disposer.DisposeAsync(serviceProvider).ConfigureAwait(false);
		}
	}
}
