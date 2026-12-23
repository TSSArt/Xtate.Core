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

using System.IO.Pipes;
using Xtate.IoC.Options;
using Xtate.Logging;
using Xtate.StateMachineHost;

namespace Xtate.IoProcessors.NamedPipe.Services;

[InstantiatedByIoC]
public class NamedPipeIoProcessorHost : ResilientIoProcessorHostBase
{
	private const int DisabledEventId = 13401;

	private const int ListeningEventId = 13402;

	public required ILogger<NamedPipeIoProcessorHost> Logger { private get; [SetByIoC] init; }

	protected override string? Address => Options.Value.Name;

	public required IOptions<NamedPipeIoProcessorOptions> Options { private get; [SetByIoC] init; }

	public required NamedPipeController NamedPipeController { private get; [SetByIoC] init; }

	public required IExternalEventDispatcher<NamedPipeIoProcessorHost> ExternalEventDispatcher { private get; [SetByIoC] init; }

	protected override async Task ProtectedBackgroundProcess()
	{
		if (!NamedPipeController.IsNamedPipeIoProcessorEnabled)
		{
			await Logger.Write(Level.Info, DisabledEventId, message: @"Named pipe host is off: Name is not set, no event is received over a pipe.").ConfigureAwait(false);

			return;
		}

		var options = Options.Value;

		await Logger.Write(
						Level.Info,
						ListeningEventId,
						$@"Named pipe host listens. Name: [{options.Name:@name}], MaxMessageSize: [{options.MaxMessageSize:@maxMessageSize}] (0 is no limit), Timeout: [{options.Timeout:@timeout}]")
					.ConfigureAwait(false);

		// Each client has a pipe of its own: the next one is opened when a client came.
		await ServeRequests(NamedPipeController.WaitForClient, ProcessEvent).ConfigureAwait(false);
	}

	private ValueTask ProcessEvent(NamedPipeServerStream pipeStream, CancellationToken token) =>
		NamedPipeController.ReceiveAndProcessEvent(pipeStream, eventMessage => ExternalEventDispatcher.Dispatch(eventMessage.TargetServiceId, eventMessage, token), token);
}
