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

using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Xtate.IoC.Options;
using Xtate.IoC.Tools;
using Xtate.IoProcessors;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;
using Xtate.Logging;
using Xtate.StateMachineHost;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>An address that is taken when the host starts is tried again, and the host listens at it once it is free.</summary>
[TestClass]
public class HttpHostTakenAddressDefectTest
{
	[TestMethod]
	[Timeout(30000)]
	public async Task AddressGetsFree_TheNextAttemptListens()
	{
		var port = TestPort.Next();
		var address = $"http://{IPAddress.Loopback}:{port}/";
		var options = Mock.Of<IOptions<HttpIoProcessorOptions>>(value => value.Value == new HttpIoProcessorOptions { Binding = address, PublicBaseUrl = address });

		// A socket and no HttpListener: outside of Windows two listeners of one process share an address.
		using var holder = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
		holder.Bind(new IPEndPoint(IPAddress.Loopback, port));
		holder.Listen(1);

		using var host = new Host(options, holder)
						 {
							 Logger = Mock.Of<ILogger<HttpIoProcessorHost>>(),
							 HttpController = new HttpController(options)
											  {
												  Logger = Mock.Of<ILogger<HttpController>>(), ExternalEventDispatcher = Mock.Of<IExternalEventDispatcher<HttpIoProcessor>>(),
												  HttpClientFactory = static () => new HttpClient()
											  },
							 DisposeTokenBase = new DisposeToken(), TaskMonitorBase = new RecordingTaskMonitor(), LoggerBase = Mock.Of<ILogger<ResilientIoProcessorHostBase>>()
						 };

		await ((IIoProcessorHost)host).Start();

		try
		{
			Assert.IsNull(await host.SecondAttempt.Task);
		}
		finally
		{
			await ((IIoProcessorHost)host).Stop();
		}
	}

	/// <summary>The address gets free after the first attempt; tells how the second one ended.</summary>
	private sealed class Host(IOptions<HttpIoProcessorOptions> options, Socket holder) : HttpIoProcessorHost(options)
	{
		private int _attempts;

		public TaskCompletionSource<Exception?> SecondAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		protected override void StartListener()
		{
			var second = ++_attempts == 2;

			try
			{
				base.StartListener();
			}
			catch (Exception exception)
			{
				holder.Close();

				if (second)
				{
					SecondAttempt.SetResult(exception);
				}

				throw;
			}

			if (second)
			{
				SecondAttempt.SetResult(null);
			}
		}
	}
}
