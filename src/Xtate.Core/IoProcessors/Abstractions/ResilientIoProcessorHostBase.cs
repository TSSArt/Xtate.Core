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

using Xtate.Logging.Extensions;
using Xtate.IoProcessors.NamedPipe.Internal;
using Xtate.Logging;

namespace Xtate.IoProcessors;

public abstract class ResilientIoProcessorHostBase : IoProcessorHostBase
{
	private const int BackgroundProcessFailedEventId = 13001;

	private const int StoppedEventId = 13002;

	public required ILogger<ResilientIoProcessorHostBase> LoggerBase { private get; [SetByIoC] init; }

	/// <summary>Where the host listens (an address or a name), for the records about the host; <see langword="null" /> when it has none.</summary>
	protected virtual string? Address => null;

	protected abstract Task ProtectedBackgroundProcess();

	protected override async ValueTask Stop()
	{
		var running = !Token.IsCancellationRequested;

		await base.Stop().ConfigureAwait(false);

		if (running)
		{
			await LoggerBase.Write(Level.Info, StoppedEventId, $@"I/O processor host stopped. Host: [{GetType().Name:@host}], Address: [{Address:@address}]").ConfigureAwait(false);
		}
	}

	protected sealed override async Task BackgroundProcess()
	{
		var delayedTries = new DelayedTries
						   {
							   MinDelay = TimeSpan.FromMilliseconds(125),
							   MaxDelay = TimeSpan.FromSeconds(60)
						   };

		var attempt = 0;

		while (!Token.IsCancellationRequested)
		{
			attempt++;

			try
			{
				await ProtectedBackgroundProcess().ConfigureAwait(false);

				return;
			}
			catch (OperationCanceledException) when (Token.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				await LogSafely.Write(() => LoggerBase.Write(Level.Error,
									   BackgroundProcessFailedEventId,
									   $@"An error occurred in the background process, it is tried again. Host: [{GetType().Name:@host}], Address: [{Address:@address}], Attempt: [{attempt:@attempt}], DelayMs: [{delayedTries.NextDelay.TotalMilliseconds:@delayMs|F0}]",
									   ex)).ConfigureAwait(false);
			}

			try
			{
				await delayedTries.Delay(Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (Token.IsCancellationRequested)
			{
				break;
			}
		}
	}
}
