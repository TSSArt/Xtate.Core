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

using Xtate.IoProcessors.NamedPipe.Internal;
using Xtate.Logging;

namespace Xtate.IoProcessors;

public abstract class ResilientIoProcessorHostBase : IoProcessorHostBase
{
	private const int BackgroundProcessFailedEventId = 13001;

	private const int StoppedEventId = 13002;

	private const int RequestFailedEventId = 13003;

	private const int TooManyRequestsEventId = 13004;

	/// <summary>How many requests are processed at a time. Those above it wait where they come from, and take no memory here.</summary>
	internal const int MaxRequestsInProgress = 256;

	/// <summary>The requests taken and not known to be done. They stay when the host has to listen again after a failure.</summary>
	private readonly List<Task> _inProgress = [];

	private Task _background = Task.CompletedTask;

	private bool _limitReported;

	public required ILogger<ResilientIoProcessorHostBase> LoggerBase { private get; [SetByIoC] init; }

	/// <summary>
	///     Where the host listens (an address or a name), for the records about the host; <see langword="null" /> when it
	///     has none.
	/// </summary>
	protected virtual string? Address => null;

	protected abstract Task ProtectedBackgroundProcess();

	/// <summary>
	///     Takes requests until the host stops, then waits for those in progress. The next request is taken as soon as one
	///     came, while that one is processed: a request that waits, for its client or for a state machine that is being
	///     resumed, holds up no other. A sender that waits for its answer before it sends again keeps its order.
	/// </summary>
	/// <param name="accept">
	///     Waits for the next request. A failure of it ends the call at once: the host does not listen any
	///     more.
	/// </param>
	/// <param name="process">Processes one request and answers it. A failure of it is recorded and ends that request only.</param>
	protected async Task ServeRequests<TRequest>(Func<CancellationToken, ValueTask<TRequest>> accept, Func<TRequest, CancellationToken, ValueTask> process)
	{
		var token = Token;

		try
		{
			while (!token.IsCancellationRequested)
			{
				_inProgress.RemoveAll(static task => task.IsCompleted);

				if (_inProgress.Count >= MaxRequestsInProgress)
				{
					if (!_limitReported)
					{
						_limitReported = true;

						await LoggerBase.Write(
											Level.Warning, TooManyRequestsEventId,
											$@"As many requests are in progress as are processed at a time, the next ones wait. It is not said again until the host starts again. Host: [{GetType().Name:@host}], Address: [{Address:@address}], Limit: [{MaxRequestsInProgress:@limit}]")
										.ConfigureAwait(false);
					}

					await Task.WhenAny(_inProgress).WaitAsync(token).ConfigureAwait(false);

					continue;
				}

				var request = await accept(token).ConfigureAwait(false);

				// On the thread pool from the start: what it does before it first waits does not delay the next request.
				_inProgress.Add(Task.Run(() => ProcessRequest(request, process, token), CancellationToken.None));
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
			// The host stops.
		}

		await Task.WhenAll(_inProgress).ConfigureAwait(false);
	}

	private async Task ProcessRequest<TRequest>(TRequest request, Func<TRequest, CancellationToken, ValueTask> process, CancellationToken token)
	{
		try
		{
			await process(request, token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
			// The host stops.
		}
		catch (Exception ex)
		{
			await LoggerBase.Write(
								token.IsCancellationRequested ? Level.Debug : Level.Warning, RequestFailedEventId,
								$@"A request failed, the host goes on with the others. Host: [{GetType().Name:@host}], Address: [{Address:@address}]", ex)
							.ConfigureAwait(false);
		}
	}

	protected override Task StartNewBackgroundProcess() => _background = base.StartNewBackgroundProcess();

	/// <summary>
	///     Returns when nothing of the host runs any more, the requests in progress included: none of them brings a state
	///     machine back into a host that is stopped, and the next start has the listener for itself.
	/// </summary>
	protected override async ValueTask Stop()
	{
		var running = !Token.IsCancellationRequested;

		await base.Stop().ConfigureAwait(false);

		// Only its end matters here: a failure of it goes to the task monitor.
		await Task.WhenAny(_background).ConfigureAwait(false);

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

		_limitReported = false;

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
				await LoggerBase.Write(
									Level.Error,
									BackgroundProcessFailedEventId,
									$@"An error occurred in the background process, it is tried again. Host: [{GetType().Name:@host}], Address: [{Address:@address}], Attempt: [{attempt:@attempt}], DelayMs: [{delayedTries.NextDelay.TotalMilliseconds:@delayMs|F0}]",
									ex)
								.ConfigureAwait(false);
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

		// Those taken before a failure, when the host stops before it listens again.
		await Task.WhenAll(_inProgress).ConfigureAwait(false);
	}
}
