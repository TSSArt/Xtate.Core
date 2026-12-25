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

using System.Net.Http;
using System.Threading;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoC.Tools;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.Services;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>A delayed event leaves through its I/O processor when its time comes.</summary>
[TestClass]
public class DelayedEventDispatchDefectTest
{
	private const int DelayMs = 1000;

	private static readonly SessionId Session = SessionId.FromString("session");

	[TestMethod]
	public async Task HttpIoProcessor_SendsADelayedEvent()
	{
		var options = Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == new HttpIoProcessorOptions { PublicBaseUrl = "http://localhost/" });
		var dispatcher = new Mock<IInternalEventDispatcher<HttpIoProcessor>>();
		var controller = new HttpController(options)
						 {
							 Logger = Mock.Of<ILogger<HttpController>>(),
							 ExternalEventDispatcher = Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>(),
							 HttpClientFactory = static () => new HttpClient()
						 };

		await SendDelayed(
			new HttpIoProcessor
			{
				SecurityContextBase = SecurityContext.FullAccess,
				HttpController = controller,
				InternalEventDispatcher = dispatcher.Object,
				InvokeIdBase = null,
				SessionIdBase = Mock.Of<IStateMachineSessionId>(value => value.SessionId == Session)
			}, controller.ToSessionTarget(Session));

		dispatcher.Verify(value => value.Dispatch(Session, It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[TestMethod]
	public async Task NamedPipeIoProcessor_SendsADelayedEvent()
	{
		var options = Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == new NamedPipeIoProcessorOptions { Name = "pipe", Host = "localhost" });
		var dispatcher = new Mock<IInternalEventDispatcher<NamedPipeIoProcessor>>();
		var controller = new NamedPipeController(options) { Logger = Mock.Of<ILogger<NamedPipeController>>() };

		await SendDelayed(
			new NamedPipeIoProcessor
			{
				SecurityContextBase = SecurityContext.FullAccess,
				NamedPipeController = controller,
				InternalEventDispatcher = dispatcher.Object,
				InvokeIdBase = null,
				SessionIdBase = Mock.Of<IStateMachineSessionId>(value => value.SessionId == Session)
			}, controller.ToSessionTarget(Session));

		dispatcher.Verify(value => value.Dispatch(Session, It.IsAny<IRouterEvent>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	/// <summary>What <c>&lt;send&gt;</c> with a delay does; ends when the event was sent or its send has failed.</summary>
	private static async Task SendDelayed(IEventRouter ioProcessor, FullUri target)
	{
		var clock = new SchedulerClock();
		var monitor = new RecordingTaskMonitor();

		await using var scheduler = new InProcEventScheduler
									{
										EventRouters = [ioProcessor],
										LoggerBase = Mock.Of<ILogger<InProcEventScheduler>>(),
										TaskMonitor = monitor,
										DisposeToken = new DisposeToken(),
										TimeProvider = clock
									};

		var outgoingEvent = new EventEntity { Name = EventName.FromString("late"), Target = target, DelayMs = DelayMs };

		await scheduler.ScheduleEvent(await ioProcessor.GetRouterEvent(outgoingEvent, CancellationToken.None), CancellationToken.None);
		clock.Advance(TimeSpan.FromMilliseconds(DelayMs));
		await monitor.WhenAll();
	}
}
