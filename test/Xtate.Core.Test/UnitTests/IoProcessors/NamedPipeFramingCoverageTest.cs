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
using System.Reflection;
using System.Threading;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.Services;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

[TestClass]
public class NamedPipeFramingCoverageTest
{
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task SenderRejectsMismatchedTimestampsAndUnknownResponseErrors(bool unknownError)
	{
		var name = Guid.NewGuid().ToString("N");
		var options = new NamedPipeIoProcessorOptions { Name = name, Timeout = TimeSpan.FromSeconds(10) };
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == options)) { Logger = Moq.Mock.Of<Xtate.Logging.ILogger<NamedPipeController>>() };
		var pipeName = (string)typeof(NamedPipeController).GetMethod(name: "GetPipeName", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(obj: null, [name])!;
		using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var server = Respond();

		try
		{
			if (unknownError)
			{
				await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
																			   await controller.SendEvent(host: null, name: null, SessionId.FromString("target"), new IncomingEvent(), timeout.Token));
			}
			else
			{
				await Assert.ThrowsExactlyAsync<ProcessorException>(async () =>
																		await controller.SendEvent(host: null, name: null, SessionId.FromString("target"), new IncomingEvent(), timeout.Token));
			}
		}
		finally
		{
			await server;
		}

		async Task Respond()
		{
			await pipe.WaitForConnectionAsync(timeout.Token);
			var read = typeof(NamedPipeController).GetMethod(name: "ReceiveMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(NamedPipeEventMessage));
			Func<Bucket, NamedPipeEventMessage> restore = bucket => new NamedPipeEventMessage(bucket);
			var request = await (ValueTask<NamedPipeEventMessage>)read.Invoke(controller, [pipe, restore, timeout.Token])!;
			using var storage = new InMemoryStorage(false);
			var bucket = new Bucket(storage);
			new NamedPipeResponseMessage(request.Timestamp.AddTicks(1)).Store(bucket);
			if (unknownError) bucket.Add(Key.Type, (NamedPipeErrorType)999);
			var length = storage.GetTransactionLogSize();
			var frame = new byte[sizeof(long) + length];
			Array.Copy(BitConverter.GetBytes((long)length), frame, sizeof(long));
			storage.WriteTransactionLogToSpan(frame.AsSpan(sizeof(long)), truncateLog: false);
			await pipe.WriteAsync(frame, offset: 0, frame.Length, timeout.Token);
		}
	}

	[TestMethod]
	public async Task OversizedOutgoingMessageIsRejectedBeforeWritingToThePipe()
	{
		var options = new NamedPipeIoProcessorOptions { Name = "test", MaxMessageSize = 1 };
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == options)) { Logger = Moq.Mock.Of<Xtate.Logging.ILogger<NamedPipeController>>() };
		using var pipe = new ChunkedPipeStream([], chunkSize: 1);
		var message = new NamedPipeEventMessage(DateTime.UtcNow, SessionId.FromString("target"), new IncomingEvent { Data = "payload" });
		var method = typeof(NamedPipeController).GetMethod(name: "SendMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(NamedPipeEventMessage));
		await Assert.ThrowsExactlyAsync<ProcessorException>(async () => await (ValueTask)method.Invoke(controller, [message, pipe, CancellationToken.None])!);
	}

	[TestMethod]
	public async Task FramedStoredMessageIsRestoredFromPayload()
	{
		using var storage = new InMemoryStorage(false);
		new Bucket(storage).Add(key: "value", value: "restored");
		var size = storage.GetTransactionLogSize();
		var frame = new byte[sizeof(long) + size];
		Array.Copy(BitConverter.GetBytes((long)size), frame, sizeof(long));
		storage.WriteTransactionLogToSpan(frame.AsSpan(sizeof(long)), truncateLog: false);
		using var pipe = new ChunkedPipeStream(frame, int.MaxValue);
		Assert.AreEqual(expected: "restored", await Receive(pipe, size));
	}

	[TestMethod]
	[DataRow(-1L)]
	[DataRow(10L)]
	[DataRow(1L)]
	public async Task InvalidOrTruncatedMessagePayloadIsRejected(long size)
	{
		using var pipe = new ChunkedPipeStream(BitConverter.GetBytes(size), int.MaxValue);
		await Assert.ThrowsExactlyAsync<ProcessorException>(async () => await Receive(pipe, maximumSize: 2));
	}

	private static async Task<string> Receive(PipeStream pipe, long maximumSize)
	{
		var options = new NamedPipeIoProcessorOptions { Name = "test", MaxMessageSize = maximumSize };
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == options)) { Logger = Moq.Mock.Of<Xtate.Logging.ILogger<NamedPipeController>>() };
		var method = typeof(NamedPipeController).GetMethod(name: "ReceiveMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(string));

		static string Factory(Bucket bucket) => bucket.GetString("value")!;

		return await (ValueTask<string>)method.Invoke(controller, [pipe, (Func<Bucket, string>)Factory, CancellationToken.None])!;
	}

	[TestMethod]
	public async Task CompleteFrameIsReadIntoTheProvidedBuffer()
	{
		using var stream = new ChunkedPipeStream([1, 2, 3, 4], chunkSize: 4);
		var buffer = new byte[4];
		Assert.AreEqual(expected: 4L, await Read(stream, buffer, length: 4));
		CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, buffer);
	}

	[TestMethod]
	public async Task EndOfStreamReturnsActualByteCountForTruncatedLargeFrame()
	{
		using var stream = new ChunkedPipeStream([1, 2, 3], chunkSize: 2);
		Assert.AreEqual(expected: 3L, await Read(stream, new byte[1], int.MaxValue));
	}

	[TestMethod]
	public async Task EndOfStreamBeforeFrameReturnsZero()
	{
		using var stream = new ChunkedPipeStream([], chunkSize: 4);
		Assert.AreEqual(expected: 0L, await Read(stream, new byte[4], length: 4));
	}

	[TestMethod]
	public async Task FragmentedFrameIsReadUntilRequestedLength()
	{
		using var stream = new ChunkedPipeStream([1, 2, 3, 4], chunkSize: 2);
		var buffer = new byte[4];
		Assert.AreEqual(expected: 4L, await Read(stream, buffer, length: 4));
		CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, buffer);
	}

	private static async Task<long> Read(PipeStream stream, byte[] buffer, long length) =>
		await (ValueTask<long>)typeof(NamedPipeController).GetMethod(name: "ReadAtLeast", BindingFlags.Static | BindingFlags.NonPublic)!
														  .Invoke(obj: null, [stream, buffer, length, CancellationToken.None])!;

	private sealed class ChunkedPipeStream(byte[] data, int chunkSize) : PipeStream(PipeDirection.In, bufferSize: 0)
	{
		private int _position;

		public override Task<int> ReadAsync(byte[] buffer,
											int offset,
											int count,
											CancellationToken cancellationToken)
		{
			var length = Math.Min(Math.Min(chunkSize, count), data.Length - _position);
			Array.Copy(data, _position, buffer, offset, length);
			_position += length;

			return Task.FromResult(length);
		}
	}
}
