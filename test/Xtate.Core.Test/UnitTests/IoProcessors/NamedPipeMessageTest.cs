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
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoProcessors.NamedPipe;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>What one process sends over a pipe is what the other one gets.</summary>
[TestClass]
public class NamedPipeMessageTest
{
	private static readonly DateTime Timestamp = new DateTime(year: 2026, month: 7, day: 12, hour: 10, minute: 20, second: 30, DateTimeKind.Utc).AddTicks(1);

	private static DataModelList Transfer(DataModelList message) => DataModelConverter.FromBinary(DataModelConverter.ToBinary(message)).AsList();

	private static NamedPipeEventMessage Transfer(ServiceId target, IncomingEvent incomingEvent) =>
		new(Transfer(new NamedPipeEventMessage(Timestamp, target, incomingEvent).ToDataModel()));

	private static NamedPipeResponseMessage Transfer(NamedPipeResponseMessage message) => new(Transfer(message.ToDataModel()));

	[TestMethod]
	public void EventKeepsItsFields()
	{
		var source = new IncomingEvent
					 {
						 Name = EventName.FromString("event.name"),
						 Type = EventType.External,
						 SendId = SendId.FromString("send-id"),
						 Origin = new FullUri("https://example.test/origin#fragment"),
						 OriginType = new FullUri("https://example.test/origin-type"),
						 InvokeId = InvokeId.FromString(invokeId: "child", uniqueInvokeId: "unique-child"),
						 Data = "payload"
					 };

		var result = Transfer(SessionId.FromString("target"), source);

		Assert.AreEqual(Timestamp, result.Timestamp);
		Assert.AreEqual(SessionId.FromString("target"), result.TargetServiceId);
		Assert.AreEqual(expected: "event.name", result.Name.ToString());
		Assert.AreEqual(EventType.External, result.Type);
		Assert.AreEqual(expected: "send-id", result.SendId?.Value);
		Assert.AreEqual(expected: "https://example.test/origin#fragment", result.Origin?.ToString());
		Assert.AreEqual(expected: "https://example.test/origin-type", result.OriginType?.ToString());
		Assert.AreEqual(expected: "child", result.InvokeId?.Value);
		Assert.AreEqual(expected: "unique-child", result.InvokeId?.UniqueId.Value);
		Assert.AreEqual(expected: "payload", result.Data.AsString());
	}

	[TestMethod]
	public void EventWithoutFieldsHasNone()
	{
		var result = Transfer(SessionId.FromString("target"), new IncomingEvent { Type = EventType.External });

		Assert.IsTrue(result.Name.IsDefault);
		Assert.IsNull(result.SendId);
		Assert.IsNull(result.Origin);
		Assert.IsNull(result.OriginType);
		Assert.IsNull(result.InvokeId);
		Assert.IsTrue(result.Data.IsUndefined);
	}

	[TestMethod]
	public void InvokeIsATarget()
	{
		var both = Transfer(InvokeId.FromString(invokeId: "child", uniqueInvokeId: "unique-child"), new IncomingEvent { Type = EventType.External }).TargetServiceId;
		var unique = Transfer(InvokeId.FromString("unique"), new IncomingEvent { Type = EventType.External }).TargetServiceId;

		Assert.AreEqual(expected: "child", both.Value);
		Assert.AreEqual(expected: "unique-child", ((InvokeId)both).UniqueId.Value);
		Assert.IsInstanceOfType<UniqueInvokeId>(unique);
		Assert.AreEqual(expected: "unique", unique.Value);
	}

	/// <summary>JSON would lose all of it.</summary>
	[TestMethod]
	public void DataKeepsTypesAndCyclesAndIsConstant()
	{
		var data = new DataModelList { { "long", 9007199254740993L }, { "text", "2026-01-02" }, { "nothing", DataModelValue.Undefined } };
		data.Add(key: "self", data);

		var result = Transfer(SessionId.FromString("target"), new IncomingEvent { Type = EventType.External, Data = data }).Data.AsList();

		Assert.AreEqual(expected: 9007199254740993L, result["long"].AsNumber().ToInt64());
		Assert.AreEqual(expected: "2026-01-02", result["text"].AsString());
		Assert.AreEqual(expected: 4, result.Count);
		Assert.AreSame(result, result["self"].AsList());
		Assert.AreEqual(DataModelAccess.Constant, result.Access);
	}

	[TestMethod]
	[DataRow("timestamp")]
	[DataRow("targetSessionId")]
	[DataRow("type")]
	public void EventWithoutARequiredFieldIsRefused(string key)
	{
		var message = new NamedPipeEventMessage(Timestamp, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External }).ToDataModel();
		message.RemoveAll(key);

		Assert.ThrowsExactly<InvalidDataException>(() => new NamedPipeEventMessage(message));
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(999)]
	public void EventOfAnUnknownTypeIsRefused(int type)
	{
		var message = new NamedPipeEventMessage(Timestamp, SessionId.FromString("target"), new IncomingEvent { Type = EventType.External }).ToDataModel();
		message["type"] = type;

		Assert.ThrowsExactly<InvalidDataException>(() => new NamedPipeEventMessage(message));
	}

	[TestMethod]
	public void ResponseOfSuccessKeepsTheTimestamp()
	{
		var result = Transfer(new NamedPipeResponseMessage(Timestamp));

		Assert.AreEqual(Timestamp, result.Timestamp);
		Assert.AreEqual(NamedPipeErrorType.None, result.ErrorType);
		Assert.IsNull(result.ExceptionMessage);
		Assert.IsNull(result.ExceptionText);
		Assert.IsNull(result.HostUri);
	}

	[TestMethod]
	public void ResponseOfFailureKeepsTheMessage()
	{
		var result = Transfer(new NamedPipeResponseMessage(timestamp: null, new InvalidOperationException("failure detail")));

		Assert.IsNull(result.Timestamp);
		Assert.AreEqual(NamedPipeErrorType.Exception, result.ErrorType);
		Assert.AreEqual(expected: "failure detail", result.ExceptionMessage);
#if DEBUG
		Assert.Contains(substring: "InvalidOperationException", result.ExceptionText!);
#else
		Assert.IsNull(result.ExceptionText);
#endif
	}

	[TestMethod]
	public void ResponseOfRedirectKeepsTheAddress()
	{
		var result = Transfer(new NamedPipeResponseMessage(Timestamp, new Uri("net.pipe://server/other/")));

		Assert.AreEqual(NamedPipeErrorType.Redirect, result.ErrorType);
		Assert.AreEqual(new Uri("net.pipe://server/other/"), result.HostUri);
	}
}
