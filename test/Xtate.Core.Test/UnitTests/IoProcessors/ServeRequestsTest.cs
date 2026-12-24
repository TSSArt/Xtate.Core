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

using System.Threading;
using System.Threading.Channels;
using Xtate.IoC.Tools;
using Xtate.IoProcessors;
using Xtate.Logging;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>
///     How a host of an I/O processor serves requests beside each other (<see cref="ResilientIoProcessorHostBase" />
///     ).
/// </summary>
[TestClass]
public class ServeRequestsTest
{
	private const int HostFailedEventId = 13001;

	private const int RequestFailedEventId = 13003;

	private const int TooManyRequestsEventId = 13004;

	private readonly RecordingLog _log = new();

	private readonly Signal _logged = new();

	private readonly RecordingTaskMonitor _monitor = new();

	public ServeRequestsTest() =>
		_log.OnWrite = _ =>
					   {
						   _logged.Raise();

						   return default;
					   };

	[TestMethod]
	[Timeout(30000)]
	public async Task AsManyRequestsInProgressAsAllowed_NextOneIsTakenWhenOneOfThemIsDone()
	{
		var host = CreateHost();
		await host.Start();

		for (var i = 0; i < ResilientIoProcessorHostBase.MaxRequestsInProgress; i++)
		{
			await host.Send();
		}

		var requests = await host.WaitForRequests(ResilientIoProcessorHostBase.MaxRequestsInProgress);
		var next = host.Send();
		await WaitForRecord(TooManyRequestsEventId);
		Assert.IsFalse(next.IsCompleted);

		requests[0].SetResult();
		await next;
		var last = (await host.WaitForRequests(1)).Single();

		foreach (var request in requests.Skip(1).Append(last))
		{
			request.SetResult();
		}

		await host.Stop();
		await _monitor.WhenAll();

		Assert.AreEqual(Level.Warning, _log.Single(TooManyRequestsEventId).Level);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task RequestFails_IsRecordedAndTheNextOneIsServed()
	{
		var host = CreateHost();
		await host.Start();

		await host.Send();
		(await host.WaitForRequests(1)).Single().SetException(new InvalidOperationException("the client is gone"));
		await WaitForRecord(RequestFailedEventId);

		await host.Send();
		(await host.WaitForRequests(1)).Single().SetResult();

		await host.Stop();
		await _monitor.WhenAll();

		var failure = _log.Single(RequestFailedEventId);
		Assert.AreEqual(Level.Warning, failure.Level);
		Assert.AreEqual(expected: "InvalidOperationException", failure.ExceptionType);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task HostStops_WaitsForTheRequestInProgress()
	{
		var host = CreateHost();
		await StartAgain(host);
		await host.Send();
		var request = (await host.WaitForRequests(1)).Single();

		var stop = host.Stop().AsTask();
		Assert.IsFalse(await EndsByItself(stop));

		request.SetResult();
		await stop;
	}

	/// <summary>The host listens again after a failure, and still knows the requests it took before.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task NextRequestCannotBeTaken_HostTriesAgainAndItsStopWaitsForTheRequestInProgress()
	{
		var host = CreateHost();
		await StartAgain(host);
		await host.Send();
		var first = (await host.WaitForRequests(1)).Single();

		host.FailNextAccept();
		await WaitForRecord(HostFailedEventId);

		await host.Send();
		(await host.WaitForRequests(1)).Single().SetResult();

		var stop = host.Stop().AsTask();
		Assert.IsFalse(await EndsByItself(stop));

		first.SetResult();
		await stop;
	}

	/// <summary>The host was started and stopped before: a stop has run once, so the next one takes no time to load its code.</summary>
	private static async Task StartAgain(TestHost host)
	{
		await host.Start();
		await host.Stop();
		await host.Start();
	}

	/// <summary>
	///     Whether the task ends while nothing else happens: it gets many turns of the thread pool, more than a stop
	///     needs.
	/// </summary>
	private static async Task<bool> EndsByItself(Task task)
	{
		for (var turn = 0; turn < 10000 && !task.IsCompleted; turn++)
		{
			await Task.Run(static () => { });
		}

		return task.IsCompleted;
	}

	private Task WaitForRecord(int eventId) => _logged.WaitFor(() => _log.Has(eventId), () => $"record {eventId}");

	private TestHost CreateHost() => new() { DisposeTokenBase = new DisposeToken(), TaskMonitorBase = _monitor, LoggerBase = _log.CreateLogger<ResilientIoProcessorHostBase>() };

	/// <summary>Each request ends when the test says so.</summary>
	private sealed class TestHost : ResilientIoProcessorHostBase
	{
		private readonly Channel<TaskCompletionSource> _inProgress = Channel.CreateUnbounded<TaskCompletionSource>();

		/// <summary>Without room: a request is sent when the host takes it.</summary>
		private readonly SemaphoreSlim _sent = new(0);

		private readonly SemaphoreSlim _taken = new(0);

		private volatile bool _failAccept;

		public new ValueTask Start() => base.Start();

		public new ValueTask Stop() => base.Stop();

		public void FailNextAccept()
		{
			_failAccept = true;
			_sent.Release();
		}

		public Task Send()
		{
			_sent.Release();

			return _taken.WaitAsync();
		}

		public async Task<IReadOnlyList<TaskCompletionSource>> WaitForRequests(int count)
		{
			var requests = new List<TaskCompletionSource>();

			while (requests.Count < count)
			{
				requests.Add(await _inProgress.Reader.ReadAsync());
			}

			return requests;
		}

		protected override Task ProtectedBackgroundProcess() => ServeRequests(Accept, Process);

		private async ValueTask<TaskCompletionSource> Accept(CancellationToken token)
		{
			await _sent.WaitAsync(token);

			if (_failAccept)
			{
				_failAccept = false;

				throw new InvalidOperationException("the listener failed");
			}

			_taken.Release();

			return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		}

		private async ValueTask Process(TaskCompletionSource request, CancellationToken token)
		{
			await _inProgress.Writer.WriteAsync(request, CancellationToken.None);

			await request.Task;
		}
	}
}
