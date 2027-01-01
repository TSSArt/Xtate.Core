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
using System.IO.Pipes;
using System.Reflection;
using System.Threading;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.IoProcessors.NamedPipe;
using Xtate.IoProcessors.NamedPipe.Services;
using Xtate.Logging;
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
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == options)) { Logger = Mock.Of<ILogger<NamedPipeController>>() };
		var pipeName = (string)typeof(NamedPipeController).GetMethod(name: "GetPipeName", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(obj: null, [name])!;
		using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var server = Respond();

		try
		{
			if (unknownError)
			{
				await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
																			   await controller.SendEvent(
																				   host: null, name: null, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External },
																				   timeout.Token));
			}
			else
			{
				await Assert.ThrowsExactlyAsync<ProcessorException>(async () =>
																		await controller.SendEvent(
																			host: null, name: null, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External }, timeout.Token));
			}
		}
		finally
		{
			await server;
		}

		async Task Respond()
		{
			await pipe.WaitForConnectionAsync(timeout.Token);
			var request = new NamedPipeEventMessage(await Receive(controller, pipe, timeout.Token));
			var response = new NamedPipeResponseMessage(request.Timestamp.AddTicks(1)).ToDataModel();
			if (unknownError) response["errorType"] = 999;
			var frame = Frame(DataModelConverter.ToBinary(response));
			await pipe.WriteAsync(frame, offset: 0, frame.Length, timeout.Token);
		}
	}

	/// <summary>Nobody listens on the pipe: the event is refused before the sender connects.</summary>
	[TestMethod]
	[DataRow(1, 1, DisplayName = "Larger than the limit")]
	[DataRow(0, 64, DisplayName = "Nested too deep")]
	public async Task EventThatCannotBeSentIsRefusedBeforeTheConnection(int maxMessageSize, int levels)
	{
		var options = new NamedPipeIoProcessorOptions { Name = Guid.NewGuid().ToString("N"), MaxMessageSize = maxMessageSize };
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == options)) { Logger = Mock.Of<ILogger<NamedPipeController>>() };
		var data = new DataModelList();

		for (var level = 1; level < levels; level++)
		{
			data = new DataModelList { data };
		}

		await Assert.ThrowsExactlyAsync<ProcessorException>(async () =>
																await controller.SendEvent(
																	host: null, name: null, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External, Data = data },
																	CancellationToken.None));
	}

	[TestMethod]
	public async Task FramedMessageIsRestoredFromPayload()
	{
		var content = DataModelConverter.ToBinary(new DataModelList { { "value", "restored" } });
		using var pipe = new ChunkedPipeStream(Frame(content), int.MaxValue);
		var message = await Receive(pipe, content.Length);
		Assert.AreEqual(expected: "restored", message["value"].AsString());
	}

	[TestMethod]
	public async Task PayloadThatIsNoMessageIsRejected()
	{
		using var pipe = new ChunkedPipeStream(Frame([0xFF, 0xFF]), int.MaxValue);
		await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await Receive(pipe, maximumSize: 2));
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

	private static byte[] Frame(byte[] content) => [.. BitConverter.GetBytes((long)content.Length), .. content];

	private static async Task<DataModelList> Receive(PipeStream pipe, long maximumSize)
	{
		var options = new NamedPipeIoProcessorOptions { Name = "test", MaxMessageSize = maximumSize };
		var controller = new NamedPipeController(Mock.Of<IOptions<NamedPipeIoProcessorOptions>>(value => value.Value == options)) { Logger = Mock.Of<ILogger<NamedPipeController>>() };

		return await Receive(controller, pipe, CancellationToken.None);
	}

	private static async Task<DataModelList> Receive(NamedPipeController controller, PipeStream pipe, CancellationToken token) =>
		await (ValueTask<DataModelList>)typeof(NamedPipeController).GetMethod(name: "ReceiveMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(controller, [pipe, token])!;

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
