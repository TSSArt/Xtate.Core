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

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Xtate.Logging;

namespace Xtate.StateMachineHost.Services;

public class StateMachineHost : IStateMachineHost
{
	private const int StartFailedEventId = 14701;

	private const int HostStartedEventId = 14702;

	private const int StartedEventId = 14703;

	private const int StoppingEventId = 14704;

	private const int StopFailedEventId = 14705;

	private const int StoppedEventId = 14706;

	private const int StateMachinesNotStartedEventId = 14707;

	private readonly Stack<IIoProcessorHost> _ioProcessorHosts = new();

	public required ILogger<StateMachineHost> LoggerBase { private get; [SetByIoC] init; }

	public required IAsyncEnumerable<IIoProcessorHost> IoProcessorHosts { private get; [SetByIoC] init; }

	public required IStateMachineScopeManager StateMachineScopeManager { private get; [SetByIoC] init; }

#region Interface IStateMachineHost

	ValueTask IStateMachineHost.Start() => Start();

	ValueTask IStateMachineHost.Stop() => Stop();

#endregion

	protected virtual async ValueTask Start()
	{
		try
		{
			await foreach (var ioProcessorHost in IoProcessorHosts.ConfigureAwait(false))
			{
				_ioProcessorHosts.Push(ioProcessorHost);

				try
				{
					await ioProcessorHost.Start().ConfigureAwait(false);
				}
				catch (Exception ex)
				{
					await LoggerBase.Write(Level.Error, StartFailedEventId, $@"I/O processor host failed to start. Host: [{ioProcessorHost.GetType().Name:@host}]", ex).ConfigureAwait(false);

					throw;
				}

				await LoggerBase.Write(Level.Info, HostStartedEventId, $@"I/O processor host started. Host: [{ioProcessorHost.GetType().Name:@host}]").ConfigureAwait(false);
			}

			try
			{
				await StartStateMachines().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				await LoggerBase.Write(
									Level.Error, StateMachinesNotStartedEventId,
									$@"State machines of the host failed to start: the host does not start and its I/O processor hosts are stopped. IoProcessorHosts: [{_ioProcessorHosts.Count:@count}]",
									ex)
								.ConfigureAwait(false);

				throw;
			}
		}
		catch
		{
			// The hosts that run are not left behind when the host does not start: nobody else knows them.
			await StopIoProcessorHosts(failures: null).ConfigureAwait(false);

			throw;
		}

		await LoggerBase.Write(Level.Info, StartedEventId, $@"State machine host started. IoProcessorHosts: [{_ioProcessorHosts.Count:@count}]").ConfigureAwait(false);
	}

	/// <summary>
	///     Starts the state machines the host has at its start, once every I/O processor host runs: their events can go out
	///     and come in. A failure fails the start, and the I/O processor hosts are stopped again.
	/// </summary>
	protected virtual ValueTask StartStateMachines() => default;

	protected virtual async ValueTask Stop()
	{
		var stopwatch = Stopwatch.StartNew();

		await LoggerBase.Write(Level.Info, StoppingEventId, $@"State machine host is stopping. IoProcessorHosts: [{_ioProcessorHosts.Count:@count}]").ConfigureAwait(false);

		var failures = new List<Exception>();

		await StopIoProcessorHosts(failures).ConfigureAwait(false);

		// The state machines are destroyed whatever happened to the I/O processors: nothing else would end them.
		try
		{
			await StateMachineScopeManager.DestroyAll().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			failures.Add(ex);
		}

		await LoggerBase.Write(Level.Info, StoppedEventId, $@"State machine host stopped. Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}], Failures: [{failures.Count:@failures}]")
						.ConfigureAwait(false);

		switch (failures.Count)
		{
			case 1: ExceptionDispatchInfo.Capture(failures[0]).Throw(); break;

			case > 1: throw new AggregateException(failures);
		}
	}

	/// <summary>
	///     Stops every I/O processor host that was started, the last started first, also when one fails. A failure is
	///     recorded with the type of its host, and added to <paramref name="failures" /> when the caller wants it.
	/// </summary>
	private async ValueTask StopIoProcessorHosts(List<Exception>? failures)
	{
		while (_ioProcessorHosts.Count > 0)
		{
			var ioProcessorHost = _ioProcessorHosts.Pop();

			try
			{
				await ioProcessorHost.Stop().ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				await LoggerBase.Write(Level.Error, StopFailedEventId, $@"I/O processor host failed to stop. Host: [{ioProcessorHost.GetType().Name:@host}]", ex).ConfigureAwait(false);

				failures?.Add(ex);
			}
		}
	}
}
