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

using System.Net;
using System.Net.Http;
using System.Threading;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoC.Tools;
using Xtate.IoProcessors;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.Services;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>
///     The delivery of an event may take long: its tree is resumed first, or its state machine is being started. An event
///     for a state machine of another tree does not wait for that.
/// </summary>
[TestClass]
public class IoProcessorHostBusyTargetDefectTest
{
	private static readonly SessionId Busy = SessionId.FromString("busy");

	private static readonly SessionId Free = SessionId.FromString("free");

	private readonly TaskCompletionSource _busyIsReached = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly TaskCompletionSource _busyIsReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

	[TestMethod]
	public async Task HttpHost_OneTargetIsBusy_DeliversTheEventOfAnother()
	{
		var address = $"http://{IPAddress.Loopback}:{TestPort.Next()}/";
		var options = Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == new HttpIoProcessorOptions { Binding = address, PublicBaseUrl = address });
		var monitor = new RecordingTaskMonitor();
		using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
		using var host = new LoopbackHttpHost(options)
						 {
							 Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
							 HttpController = new HttpController(options)
											  {
												  Logger = Mock.Of<ILogger<HttpController>>(), ExternalEventDispatcher = CreateDispatcher<HttpIoProcessor>(),
												  HttpClientFactory = static () => new HttpClient()
											  },
							 DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor, LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
						 };

		await AssertFreeIsNotHeldUp(
			host, monitor, async (target, token) =>
						   {
							   await host.Started.Task.WaitAsync(token);
							   await client.PostAsync(address + "session/" + target.Value, content: null, token);
						   });
	}

	[TestMethod]
	public async Task NamedPipeHost_OneTargetIsBusy_DeliversTheEventOfAnother()
	{
		var pipeOptions = new NamedPipeIoProcessorOptions { Name = "host-" + Guid.NewGuid().ToString("N"), Timeout = TimeSpan.FromSeconds(10) };
		var options = Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == pipeOptions);
		var controller = new NamedPipeController(options) { Logger = Mock.Of<ILogger<NamedPipeController>>() };
		var monitor = new RecordingTaskMonitor();
		var host = new NamedPipeIoProcessorHost
				   {
					   Logger = Mock.Of<ILogger<NamedPipeIoProcessorHost>>(), Options = options, NamedPipeController = controller,
					   ExternalEventDispatcher = CreateDispatcher<NamedPipeIoProcessorHost>(),
					   DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor, LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
				   };

		await AssertFreeIsNotHeldUp(
			host, monitor, (target, token) => controller.SendEvent(host: null, name: null, target, new IncomingEvent { Type = EventType.External, Name = (EventName)"event" }, token).AsTask());
	}

	private async Task AssertFreeIsNotHeldUp(IIoProcessorHost host, RecordingTaskMonitor monitor, Func<SessionId, CancellationToken, Task> send)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await host.Start();

		try
		{
			var busy = send(Busy, CancellationToken.None);
			await _busyIsReached.Task.WaitAsync(timeout.Token);

			try
			{
				await send(Free, timeout.Token);
			}
			finally
			{
				_busyIsReady.SetResult();
			}

			await busy;
		}
		finally
		{
			await host.Stop();
			await monitor.WhenAll();
		}
	}

	private IExternalEventDispatcher<TSource> CreateDispatcher<TSource>()
	{
		var dispatcher = new Mock<IExternalEventDispatcher<TSource>>();
		dispatcher.Setup(static value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Returns((ServiceId target, IIncomingEvent _, CancellationToken _) => target.Equals(Busy) ? Deliver() : default);

		return dispatcher.Object;
	}

	private async ValueTask Deliver()
	{
		_busyIsReached.TrySetResult();

		await _busyIsReady.Task;
	}
}
