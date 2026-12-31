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
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.StateMachine;

namespace Xtate.IoProcessors.NamedPipe;

public class NamedPipeEventMessage : IncomingEvent
{
	private const string TimestampKey = @"timestamp";

	private const string TargetSessionIdKey = @"targetSessionId";

	private const string TargetInvokeIdKey = @"targetInvokeId";

	private const string NameKey = @"name";

	private const string TypeKey = @"type";

	private const string SendIdKey = @"sendId";

	private const string OriginKey = @"origin";

	private const string OriginTypeKey = @"originType";

	private const string InvokeIdKey = @"invokeId";

	private const string DataKey = @"data";

	public NamedPipeEventMessage(DateTime timestamp, ServiceId targetServiceId, IIncomingEvent incomingEvent) : base(incomingEvent)
	{
		Timestamp = timestamp;
		TargetServiceId = targetServiceId;
	}

	/// <param name="message">What <see cref="ToDataModel" /> of the sender returned.</param>
	/// <exception cref="InvalidDataException">There is no timestamp, no target or no known type.</exception>
	public NamedPipeEventMessage(DataModelList message)
	{
		Timestamp = message[TimestampKey].AsDateTimeOrDefault()?.ToDateTime() ?? throw new InvalidDataException(Resources.Exception_IncorrectDataFormat);
		TargetServiceId = (ServiceId?)ToSessionId(message[TargetSessionIdKey]) ?? ToInvokeId(message[TargetInvokeIdKey]) ?? throw new InvalidDataException(Resources.Exception_IncorrectDataFormat);
		Name = EventName.FromString(message[NameKey].AsStringOrDefault());
		Type = ToEventType(message[TypeKey]);
		SendId = message[SendIdKey].AsStringOrDefault() is { } sendId ? SendId.FromString(sendId) : null;
		Origin = message[OriginKey].AsStringOrDefault() is { } origin ? new FullUri(origin) : null;
		OriginType = message[OriginTypeKey].AsStringOrDefault() is { } originType ? new FullUri(originType) : null;
		InvokeId = ToInvokeId(message[InvokeIdKey]);
		Data = message[DataKey];
	}

	public DateTime Timestamp { get; }

	public ServiceId TargetServiceId { get; }

	public DataModelList ToDataModel() =>
		new()
		{
			{ TimestampKey, Timestamp },
			{ TargetSessionIdKey, (TargetServiceId as SessionId)?.Value },
			{ TargetInvokeIdKey, FromInvokeId(TargetServiceId as InvokeId) },
			{ NameKey, Name.ToString() },
			{ TypeKey, (int)Type },
			{ SendIdKey, SendId?.Value },
			{ OriginKey, Origin?.ToString() },
			{ OriginTypeKey, OriginType?.ToString() },
			{ InvokeIdKey, FromInvokeId(InvokeId) },
			{ DataKey, Data }
		};

	/// <summary>An event without a type is refused here: a state machine that gets it fails.</summary>
	private static EventType ToEventType(DataModelValue value) =>
		(EventType?)value.AsNumberOrDefault()?.ToInt32() is { } type and (EventType.Platform or EventType.Internal or EventType.External)
			? type
			: throw new InvalidDataException(Resources.Exception_IncorrectDataFormat);

	private static SessionId? ToSessionId(DataModelValue value) => value.AsStringOrDefault() is { } sessionId ? SessionId.FromString(sessionId) : null;

	/// <summary>An invoke has two identifiers: the one of the document and the unique one. They may be the same.</summary>
	private static DataModelList? FromInvokeId(InvokeId? invokeId) => invokeId is not null ? [invokeId.Value, invokeId.UniqueId.Value] : null;

	private static InvokeId? ToInvokeId(DataModelValue value) =>
		value[0].AsStringOrDefault() is { } invokeId && value[1].AsStringOrDefault() is { } uniqueId ? InvokeId.FromString(invokeId, uniqueId) : null;
}
