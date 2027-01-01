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

using System.Threading;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoC.Tools;
using Xtate.IoProcessors;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.Services;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

[TestClass]
public class IoProcessorHostRequestFailureTest
{
	[TestMethod]
	public async Task NamedPipeHost_MessageFailsToProcess_KeepsServingOtherMessages()
	{
		var name = "host-" + Guid.NewGuid().ToString("N");
		var pipeOptions = new NamedPipeIoProcessorOptions { Name = name, Timeout = TimeSpan.FromSeconds(10) };
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == pipeOptions)) { Logger = Mock.Of<ILogger<NamedPipeController>>() };
		var dispatcher = new Mock<IExternalEventDispatcher<NamedPipeIoProcessorHost>>();
		dispatcher.SetupSequence(static value => value.Dispatch(It.IsAny<ServiceId>(), It.IsAny<IIncomingEvent>(), It.IsAny<CancellationToken>()))
				  .Throws(new InvalidOperationException("the machine refuses the event"))
				  .Returns(ValueTask.CompletedTask);
		var logger = new Mock<ILogger<ResilientIoProcessorHostBase>>();
		var monitor = new CapturingTaskMonitor();
		var host = new NamedPipeIoProcessorHost
				   {
					   Logger = Mock.Of<ILogger<NamedPipeIoProcessorHost>>(),
					   Options = Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == pipeOptions), NamedPipeController = controller, ExternalEventDispatcher = dispatcher.Object,
					   DisposeTokenBase = new DisposeToken(), TaskMonitorBase = monitor, LoggerBase = logger.Object
				   };
		IIoProcessorHost processorHost = host;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		await processorHost.Start();

		try
		{
			var target = SessionId.FromString("receiver");

			await Assert.ThrowsAsync<ProcessorException>(async () => await controller.SendEvent(
															 host: null, name: null, target, new IncomingEvent { Type = EventType.External, Name = (EventName)"first" }, timeout.Token));
			await controller.SendEvent(host: null, name: null, target, new IncomingEvent { Type = EventType.External, Name = (EventName)"second" }, timeout.Token);

			logger.Verify(
				static value => value.Write(Level.Error, 13001, It.IsAny<string>(), It.IsAny<Exception>()), Times.Never, failMessage: "The loop of the host was left and retried after one message.");
		}
		finally
		{
			await processorHost.Stop();
			await monitor.LastTask!.WaitAsync(timeout.Token);
		}
	}

	private sealed class CapturingTaskMonitor : ITaskMonitor
	{
		public Task? LastTask { get; private set; }

	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) => LastTask = task;

		public void Forget(ValueTask valueTask, string? operation) => LastTask = valueTask.AsTask();

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) => LastTask = valueTask.AsTask();

	#endregion
	}
}
