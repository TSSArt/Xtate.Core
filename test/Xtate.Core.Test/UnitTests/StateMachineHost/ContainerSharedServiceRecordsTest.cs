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

using Xtate.Class;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost.DependencyInjection;
using IServiceProvider = Xtate.IoC.IServiceProvider;

namespace Xtate.Core.Test.UnitTests.StateMachineHost;

/// <summary>
///     A service shared within the container serves every state machine, so its records carry the name and the session id
///     of
///     none of them, also when a state machine asks for it first. A service of the scope of a state machine carries both.
/// </summary>
[TestClass]
public class ContainerSharedServiceRecordsTest
{
	private const int RecordEventId = 1;

	private const string ContextSessionId = "SessionId";

	private const string ContextStateMachineName = "StateMachineName";

	[TestMethod]
	public async Task RecordsOfAContainerSharedService_HaveNoNameAndNoSessionIdOfTheStateMachineThatAskedFirst()
	{
		var log = new RecordingLog();

		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(log);
																					  services.AddSharedType<SharedService>(SharedWithin.Container);
																				  });

		await using var first = await CreateStateMachineScope(container, name: "first", sessionId: "first-session");
		await using var second = await CreateStateMachineScope(container, name: "second", sessionId: "second-session");

		var sharedOfFirst = await first.ServiceProvider.GetRequiredService<SharedService>();
		var sharedOfSecond = await second.ServiceProvider.GetRequiredService<SharedService>();

		Assert.AreSame(sharedOfFirst, sharedOfSecond);

		await sharedOfSecond.Write();

		var record = log.Single(RecordEventId);

		Assert.AreEqual(typeof(SharedService), record.Source);
		Assert.DoesNotContain(static parameter => parameter.Name == ContextSessionId, record.Parameters);
		Assert.DoesNotContain(static parameter => parameter.Name == ContextStateMachineName, record.Parameters);
	}

	[TestMethod]
	public async Task RecordsOfAScopeSharedService_HaveTheNameAndTheSessionIdOfTheirStateMachine()
	{
		var log = new RecordingLog();

		await using var container = Container.Create<StateMachineProcessorModule>(services =>
																				  {
																					  services.AddConstant<ILogProvider>(log);
																					  services.AddSharedType<SharedService>(SharedWithin.Scope);
																				  });

		await using var scope = await CreateStateMachineScope(container, name: "first", sessionId: "first-session");

		await (await scope.ServiceProvider.GetRequiredService<SharedService>()).Write();

		var record = log.Single(RecordEventId);

		Assert.AreEqual(expected: "first-session", record.Parameters.Single(static parameter => parameter.Name == ContextSessionId).Value?.ToString());
		Assert.AreEqual(expected: "first", record.Parameters.Single(static parameter => parameter.Name == ContextStateMachineName).Value);
	}

	/// <summary>The scope of a state machine, made as <c>StateMachineScopeManager</c> makes it, with the state machine loaded.</summary>
	private static async ValueTask<IServiceScope> CreateStateMachineScope(IServiceProvider container, string name, string sessionId)
	{
		var stateMachineClass = new ScxmlStringStateMachine($"""<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" name="{name}"><final id="done"/></scxml>""")
								{
									SessionId = SessionId.FromString(sessionId)
								};

		var scopeFactory = await container.GetRequiredService<IServiceScopeFactory>();
		var scope = scopeFactory.CreateScope(services =>
											 {
												 stateMachineClass.AddServices(services);
												 services.AddConstant(SecurityContext.Standard);
											 });

		await scope.ServiceProvider.GetRequiredService<IStateMachine>();

		return scope;
	}

	public class SharedService
	{
		public required ILogger<SharedService> Logger { private get; [SetByIoC] init; }

		public ValueTask Write() => Logger.Write(Level.Info, RecordEventId, message: "Shared service record");
	}
}
