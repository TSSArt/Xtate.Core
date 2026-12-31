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

using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.IoC.Options;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.IoProcessors.NamedPipe.Services;

[InstantiatedByIoC]
public class NamedPipeController(IOptions<NamedPipeIoProcessorOptions> options)
{
	private const int EventSentEventId = 13301;

	private const int ReceiveFailedEventId = 13302;

	private const int RefusalNotSentEventId = 13303;

	private const int RedirectedEventId = 13304;

	private const int RedirectFollowedEventId = 13305;

	private const string PipeScheme = @"net.pipe";

	private const string PipePrefix = "Xtate_";

	private const string SessionIdPrefix = "#_session_";

	private const string InvokeIdPrefix = "#_invoke_";

	private const PipeOptions DefaultPipeOptions = PipeOptions.WriteThrough | PipeOptions.Asynchronous;

	private static readonly IdnMapping IdnMapping = new();

	private readonly NamedPipeIoProcessorOptions _options = options.Value;

	public required ILogger<NamedPipeController> Logger { private get; [SetByIoC] init; }

	public bool IsNamedPipeIoProcessorEnabled => _options.Name is not null;

	private static string GetPipeName(string name) => PipePrefix + name.ToLowerInvariant();

	public FullUri ToInvokeTarget(InvokeId invokeId) => new(@$"net.pipe://{_options.Host}/{_options.Name}/{InvokeIdPrefix}{invokeId}");

	public FullUri ToSessionTarget(SessionId sessionId) => new(@$"net.pipe://{_options.Host}/{_options.Name}/{SessionIdPrefix}{sessionId}");

	public bool TryParseTarget(FullUri target,
							   out string? host,
							   out string? name,
							   out ServiceId serviceId)
	{
		if (TryParseHostUri(target, out host, out name))
		{
			var fragment = target.Fragment;

			if (fragment.StartsWith(SessionIdPrefix, StringComparison.Ordinal))
			{
				serviceId = SessionId.FromString(fragment[SessionIdPrefix.Length..]);

				return true;
			}

			if (fragment.StartsWith(InvokeIdPrefix, StringComparison.Ordinal))
			{
				serviceId = InvokeId.FromString(fragment[InvokeIdPrefix.Length..]);

				return true;
			}
		}

		host = null;
		name = null;
		serviceId = null!;

		return false;
	}

	/// <summary>
	///     The host and the name of the pipe in the address of a process that takes events. The host is
	///     <see langword="null" /> for this machine, the name for this process.
	/// </summary>
	private bool TryParseHostUri(Uri uri, out string? host, out string? name)
	{
		if (uri.IsAbsoluteUri && uri is { Scheme: PipeScheme, IsDefaultPort: true, Segments: ["/", var segment] } && segment.TrimEnd('/') is { Length: > 0 } pipe)
		{
			host = uri.IsLoopback || HostEquals(uri, _options.Host) ? null : uri.Host;
			name = host is null && NameEquals(pipe, _options.Name) ? null : pipe;

			return true;
		}

		host = null;
		name = null;

		return false;
	}

	/// <summary>
	///     The address of the host that has the state machine; <see langword="null" /> when no pipe of that host is known, or
	///     it is the one of this process: the host that had it before is gone, and the directory does not know it yet.
	/// </summary>
	public Uri? GetAnotherHostUri(StateMachineInAnotherHostException exception) =>
		exception.GetHostUri(PipeScheme) is { } hostUri && !(TryParseHostUri(hostUri, out var host, out var name) && host is null && name is null) ? hostUri : null;

	private static bool NameEquals(string name1, string? name2) => string.Equals(name1, name2, StringComparison.OrdinalIgnoreCase);

	private static bool HostEquals(Uri uri, string host) => uri.Host == host || string.Compare(uri.Host, host, StringComparison.OrdinalIgnoreCase) == 0 || uri.IdnHost == IdnMapping.GetAscii(host);

	/// <summary>
	///     Sends the event to the process with the address <paramref name="hostUri" />, which has the state machine in
	///     memory.
	/// </summary>
	/// <exception cref="ProcessorException">The address is none of a pipe, or that process does not take the event.</exception>
	public ValueTask SendEvent(Uri hostUri,
							   ServiceId targetServiceId,
							   IIncomingEvent incomingEvent,
							   CancellationToken token) =>
		TryParseHostUri(hostUri, out var host, out var name)
			? SendEvent(host, name, targetServiceId, incomingEvent, token)
			: throw new ProcessorException(Resources.Exception_InvalidTargetFormat);

	/// <summary>
	///     Sends the event, and once more when the process that got it answers with a redirect: the state machine is in
	///     memory of another host. A second redirect is a failure: the state machine moves, and the sender may try again.
	/// </summary>
	/// <exception cref="ProcessorException">The other side does not take the event.</exception>
	public async ValueTask SendEvent(string? host,
									 string? name,
									 ServiceId targetServiceId,
									 IIncomingEvent incomingEvent,
									 CancellationToken token)
	{
		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeoutCts.CancelAfter(_options.Timeout);

		if (await TrySendEvent(host, name, targetServiceId, incomingEvent, timeoutCts.Token).ConfigureAwait(false) is not { } hostUri)
		{
			return;
		}

		if (!TryParseHostUri(hostUri, out var redirectHost, out var redirectName))
		{
			throw new ProcessorException(Resources.Exception_InvalidTargetFormat);
		}

		// The local host of the one who answered is the machine it runs on, not this one.
		if (hostUri.IsLoopback && host is not null)
		{
			redirectHost = host;
		}

		if (await TrySendEvent(redirectHost, redirectName, targetServiceId, incomingEvent, timeoutCts.Token).ConfigureAwait(false) is not null)
		{
			throw new ProcessorException(Resources.Exception_EventIsRedirectedAgain);
		}
	}

	/// <summary>Returns the address of the host that takes the event, when the other side does not have the state machine.</summary>
	private async ValueTask<Uri?> TrySendEvent(string? host,
											   string? name,
											   ServiceId targetServiceId,
											   IIncomingEvent incomingEvent,
											   CancellationToken token)
	{
		var stopwatch = Stopwatch.StartNew();
		var pipeName = GetPipeName(name ?? _options.Name!);
		var eventMessage = new NamedPipeEventMessage(DateTime.UniqueUtcNow, targetServiceId, incomingEvent);

		// Before the connection: an event that cannot be sent is no failure of the other side.
		var frame = CreateFrame(eventMessage.ToDataModel());

		var pipeStream = new NamedPipeClientStream(host ?? @".", pipeName, PipeDirection.InOut, DefaultPipeOptions);

		await using (pipeStream.ConfigureAwait(false))
		{
			// .NET Framework: the token lives no longer than the pipe, as in WaitForClient.
			using var pipeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
			token = pipeCts.Token;

			await pipeStream.ConnectAsync(token).ConfigureAwait(false);

			await pipeStream.WriteAsync(frame, offset: 0, frame.Length, token).ConfigureAwait(false);

			var responseMessage = new NamedPipeResponseMessage(await ReceiveMessage(pipeStream, token).ConfigureAwait(false));

			switch (responseMessage.ErrorType)
			{
				case NamedPipeErrorType.None:
					if (responseMessage.Timestamp is not null && eventMessage.Timestamp != responseMessage.Timestamp)
					{
						throw new ProcessorException(Res.Format(Resources.Exception_InvalidTimestampActualExpected, responseMessage.Timestamp, eventMessage.Timestamp));
					}

					break;

				case NamedPipeErrorType.Exception:
					throw new ProcessorException(Res.Format(Resources.Exception_ErrorOnEventConsumerSide, responseMessage.ExceptionMessage, responseMessage.ExceptionText));

				case NamedPipeErrorType.Redirect when responseMessage.HostUri is { } hostUri:
					await Logger.Write(
									Level.Debug,
									RedirectFollowedEventId,
									$@"Event is redirected to another host. Host: [{host ?? @".":@host}], PipeName: [{pipeName:@pipeName}], TargetServiceId: [{targetServiceId:@targetServiceId}], EventName: [{incomingEvent.Name:@eventName}], Location: [{hostUri.ToLogString():@location}]")
								.ConfigureAwait(false);

					return hostUri;

				default:
					throw Infra.Unmatched(responseMessage.ErrorType);
			}

			// A failure goes to the sender, which logs it; this record adds where the event went.
			await Logger.Write(
							Level.Debug,
							EventSentEventId,
							$@"Event is delivered over a pipe. Host: [{host ?? @".":@host}], PipeName: [{pipeName:@pipeName}], TargetServiceId: [{targetServiceId:@targetServiceId}], EventName: [{incomingEvent.Name:@eventName}], SendId: [{incomingEvent.SendId:@sendId}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")
						.ConfigureAwait(false);

			return null;
		}
	}

	/// <summary>Opens a pipe and waits for a client. The pipe goes to <see cref="ReceiveAndProcessEvent" />, which closes it.</summary>
	public async ValueTask<NamedPipeServerStream> WaitForClient(CancellationToken token)
	{
		var pipeStream = new NamedPipeServerStream(GetPipeName(_options.Name!), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, DefaultPipeOptions);

		try
		{
			// .NET Framework may leave its cancellation callback registered after an operation of the pipe is finished. On the token of the host
			// the callback would run when the host stops and fail on the closed pipe, so the token lives no longer than the pipe.
			using var pipeCts = CancellationTokenSource.CreateLinkedTokenSource(token);

			await pipeStream.WaitForConnectionAsync(pipeCts.Token).ConfigureAwait(false);

			return pipeStream;
		}
		catch
		{
			await pipeStream.DisposeAsync().ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>Receives one event from the client of the pipe, answers when it is processed, and closes the pipe.</summary>
	public async ValueTask ReceiveAndProcessEvent(NamedPipeServerStream pipeStream, Func<NamedPipeEventMessage, ValueTask> processEvent, CancellationToken token)
	{
		await using (pipeStream.ConfigureAwait(false))
		{
			// As in WaitForClient: the token lives no longer than the pipe.
			using var pipeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
			token = pipeCts.Token;

			NamedPipeEventMessage? eventMessage = null;

			try
			{
				eventMessage = new NamedPipeEventMessage(await ReceiveMessage(pipeStream, token).ConfigureAwait(false));

				await processEvent(eventMessage).ConfigureAwait(false);

				await SendResponse(new NamedPipeResponseMessage(eventMessage.Timestamp), pipeStream, token).ConfigureAwait(false);
			}
			catch (StateMachineInAnotherHostException ex) when (!token.IsCancellationRequested && GetAnotherHostUri(ex) is { } hostUri)
			{
				await Logger.Write(
								Level.Info,
								RedirectedEventId,
								$@"Event is for a state machine in another host, the sender is redirected. PipeName: [{GetPipeName(_options.Name!):@pipeName}], TargetServiceId: [{eventMessage?.TargetServiceId:@targetServiceId}], EventName: [{eventMessage?.Name:@eventName}], Location: [{hostUri.ToLogString():@location}]")
							.ConfigureAwait(false);

				await SendRefusal(new NamedPipeResponseMessage(eventMessage?.Timestamp, hostUri), pipeStream, token).ConfigureAwait(false);
			}
			catch (Exception ex) when (!token.IsCancellationRequested)
			{
				// One bad message does not end the loop of the host: the client gets the error, this is the record of it, and the next client is served.
				await Logger.Write(
								Level.Error,
								ReceiveFailedEventId,
								$@"Event received over a pipe failed. PipeName: [{GetPipeName(_options.Name!):@pipeName}], TargetServiceId: [{eventMessage?.TargetServiceId:@targetServiceId}], EventName: [{eventMessage?.Name:@eventName}]",
								ex)
							.ConfigureAwait(false);

				await SendRefusal(new NamedPipeResponseMessage(eventMessage?.Timestamp, ex), pipeStream, token).ConfigureAwait(false);
			}
		}
	}

	private async ValueTask SendRefusal(NamedPipeResponseMessage responseMessage, PipeStream pipeStream, CancellationToken token)
	{
		try
		{
			await SendResponse(responseMessage, pipeStream, token).ConfigureAwait(false);
		}
		catch (Exception ex) when (!token.IsCancellationRequested)
		{
			// The client is gone: why the event is not taken is in the record before, not in this one.
			await Logger.Write(Level.Debug, RefusalNotSentEventId, $@"The answer that the event is not taken is not sent over the pipe. PipeName: [{GetPipeName(_options.Name!):@pipeName}]", ex)
						.ConfigureAwait(false);
		}
	}

	private async ValueTask SendResponse(NamedPipeResponseMessage responseMessage, PipeStream pipeStream, CancellationToken token)
	{
		var frame = CreateFrame(responseMessage.ToDataModel());

		await pipeStream.WriteAsync(frame, offset: 0, frame.Length, token).ConfigureAwait(false);
	}

	private static async ValueTask<long> ReadAtLeast(PipeStream pipeStream,
													 byte[] buffer,
													 long length,
													 CancellationToken token)
	{
		if (length < int.MaxValue)
		{
			var offset = 0;

			while (length > 0)
			{
				var read = await pipeStream.ReadAsync(buffer, offset, (int)length, token).ConfigureAwait(false);

				if (read == 0)
				{
					return offset;
				}

				length -= read;
				offset += read;
			}

			return offset;
		}
		else
		{
			var offset = 0L;

			var interBuffer = new byte[4096];

			while (length > 0)
			{
				var toRead = (int)Math.Min(length, interBuffer.Length);
				var read = await pipeStream.ReadAsync(interBuffer, offset: 0, toRead, token).ConfigureAwait(false);

				if (read == 0)
				{
					return offset;
				}

				length -= read;
				offset += read;
			}

			return offset;
		}
	}

	private async ValueTask<DataModelList> ReceiveMessage(PipeStream pipeStream, CancellationToken token)
	{
		var buffer = new byte[sizeof(long)];
		var sizeBufReadCount = await ReadAtLeast(pipeStream, buffer, sizeof(long), token).ConfigureAwait(false);
		var messageSize = BitConverter.ToInt64(buffer, startIndex: 0);

		var maxMessageSize = _options.MaxMessageSize > 0 ? _options.MaxMessageSize : (long?)null;

		if (sizeBufReadCount != sizeof(long) || messageSize < 0 || messageSize > maxMessageSize)
		{
			throw new ProcessorException(Res.Format(Resources.Exception_NamedPipeIoProcessorMessageSizeHasWrongValueOrMissed, messageSize));
		}

		buffer = messageSize <= int.MaxValue ? ArrayPool<byte>.Shared.Rent((int)messageSize) : new byte[messageSize];

		try
		{
			var count = await ReadAtLeast(pipeStream, buffer, messageSize, token).ConfigureAwait(false);

			if (count != messageSize)
			{
				throw new ProcessorException(Res.Format(Resources.Exception_NamedPipeIoProcessorMessageReadPartially, count, messageSize));
			}

			if (count > int.MaxValue)
			{
				throw new ProcessorException(Resources.Exception_ProcessingMessagesLargerThan2GBIsNotSupported);
			}

			return DataModelConverter.FromBinary(buffer.AsSpan()[..(int)count]).AsList();
		}
		finally
		{
			if (buffer.LongLength <= int.MaxValue)
			{
				ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
			}
		}
	}

	/// <summary>The bytes that go over the pipe: the size of the message, and the message.</summary>
	/// <exception cref="ProcessorException">The message is too large, or its data is nested too deep.</exception>
	private byte[] CreateFrame(DataModelList message)
	{
		byte[] content;

		try
		{
			content = DataModelConverter.ToBinary(message);
		}
		catch (InvalidOperationException ex)
		{
			throw new ProcessorException(ex.Message, ex);
		}

		var maxMessageSize = _options.MaxMessageSize;

		if (maxMessageSize > 0 && content.Length > maxMessageSize)
		{
			throw new ProcessorException(Res.Format(Resources.Exception_NamedPipeIoProcessorMessageSizeExceedsLimit, content.Length, maxMessageSize));
		}

		return [.. BitConverter.GetBytes((long)content.Length), .. content];
	}
}
