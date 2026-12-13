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

using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Xtate.DataTypes;
using Xtate.ExternalServices.SmtpClient.Services;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.ExternalServices;

[TestClass]
public class SmtpClientServiceStallTest
{
	[TestMethod]
	public async Task DestroyedInvoke_ClosesTheConnectionToAServerThatDoesNotAnswer()
	{
		using var destroy = new CancellationTokenSource();
		await using var server = new StalledSmtpServer();
		var service = CreateService(server.Port, destroy.Token);

		var result = ((IExternalService)service).GetResult().AsTask();

		try
		{
			await Within(server.Greeted, message: "The server did not get the first command.");
			destroy.Cancel();

			await Within(server.ClosedByClient, message: "The connection stayed open for 10 seconds after the invoke was destroyed.");
		}
		finally
		{
			await server.DisposeAsync();
			await Observe(result);
		}
	}

	private static async Task Within(Task task, string message)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

		try
		{
			await task.WaitAsync(timeout.Token);
		}
		catch (OperationCanceledException) when (timeout.IsCancellationRequested && !task.IsCompleted)
		{
			Assert.Fail(message);
		}
	}

	private static async Task Observe(Task task)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

		try
		{
			await task.WaitAsync(timeout.Token);
		}
		catch (Exception)
		{
			// The outcome is not what is checked; the task is only awaited so that nothing is left running.
		}
	}

	private static SmtpClientService CreateService(int port, CancellationToken destroyToken)
	{
		var parameters = new DataModelList
						 {
							 ["server"] = "127.0.0.1",
							 ["port"] = port,
							 ["from"] = "sender@example.test",
							 ["to"] = "recipient@example.test",
							 ["body"] = "body"
						 };

		return new SmtpClientService
			   {
				   ExternalServiceInvokeId = Mock.Of<IExternalServiceInvokeId>(), Logger = Mock.Of<ILogger<SmtpClientService>>(),
				   SecurityContext = SecurityContext.Standard,
				   ExternalServiceSourceBase = new ExternalServiceSource(),
				   ExternalServiceParametersBase = new ExternalServiceParameters(parameters),
				   TaskMonitorBase = new PassThroughTaskMonitor(),
				   DisposeTokenBase = new DisposeToken(destroyToken)
			   };
	}

	private sealed class ExternalServiceSource : IExternalServiceSource
	{
	#region Interface IExternalServiceSource

		public Uri? Source => null;

		public string? RawContent => null;

		public DataModelValue Content => DataModelValue.Undefined;

	#endregion
	}

	private sealed class ExternalServiceParameters(DataModelValue parameters) : IExternalServiceParameters
	{
	#region Interface IExternalServiceParameters

		public DataModelValue Parameters { get; } = parameters;

	#endregion
	}

	private sealed class PassThroughTaskMonitor : ITaskMonitor
	{
	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) { }

		public void Forget(ValueTask valueTask, string? operation) { }

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) { }

	#endregion
	}

	/// <summary>
	///     Greets the client, reads its first command and then says nothing until the client closes the connection or the
	///     server is disposed.
	/// </summary>
	private sealed class StalledSmtpServer : IAsyncDisposable
	{
		private readonly TaskCompletionSource _closedByClient = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TaskCompletionSource _greeted = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private readonly TcpListener _listener = new(IPAddress.Loopback, port: 0);

		private readonly Task _serve;

		private TcpClient? _client;

		public StalledSmtpServer()
		{
			_listener.Start();
			Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			_serve = Serve();
		}

		public int Port { get; }

		public Task Greeted => _greeted.Task;

		public Task ClosedByClient => _closedByClient.Task;

	#region Interface IAsyncDisposable

		public async ValueTask DisposeAsync()
		{
			_listener.Stop();
			_client?.Dispose();

			await _serve.ConfigureAwait(false);
		}

	#endregion

		private async Task Serve()
		{
			try
			{
				_client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
				var stream = _client.GetStream();
				var greeting = Encoding.ASCII.GetBytes("220 localhost ESMTP stalled\r\n");
				await stream.WriteAsync(greeting, offset: 0, greeting.Length).ConfigureAwait(false);

				var buffer = new byte[1024];
				var read = await stream.ReadAsync(buffer, offset: 0, buffer.Length).ConfigureAwait(false);

				if (read == 0)
				{
					_closedByClient.TrySetResult();

					return;
				}

				_greeted.TrySetResult();

				while (await stream.ReadAsync(buffer, offset: 0, buffer.Length).ConfigureAwait(false) > 0) { }

				_closedByClient.TrySetResult();
			}
			catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
			{
				// The listener or the connection was closed by the disposal of the server.
			}
		}
	}
}
