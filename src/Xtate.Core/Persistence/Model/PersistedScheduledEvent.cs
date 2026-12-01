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

using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;

namespace Xtate.Persistence;

public class PersistedScheduledEvent : ScheduledEvent, IStoreSupport
{
	public PersistedScheduledEvent(IRouterEvent routerEvent, DateTimeOffset scheduledAt) : base(routerEvent) =>
		FireOn = scheduledAt.AddMilliseconds(routerEvent.DelayMs).UtcDateTime;

	public PersistedScheduledEvent(Bucket bucket)
	{
		if (!bucket.TryGet(Key.TypeInfo, out TypeInfo storedTypeInfo) || storedTypeInfo != TypeInfo.ScheduledEvent)
		{
			throw new ArgumentException(Resources.Exception_InvalidTypeInfoValue);
		}

		var senderServiceId = bucket.GetServiceId(Key.SenderServiceId);
		Infra.NotNull(senderServiceId);

		SenderServiceId = senderServiceId;
		TargetServiceId = bucket.GetServiceId(Key.TargetServiceId);
		Name = bucket.GetEventName(Key.Name);
		Type = bucket.GetEnum(Key.Type).As<EventType>();
		SendId = bucket.GetSendId(Key.SendId);
		Origin = bucket.GetFullUri(Key.Origin);
		OriginType = bucket.GetFullUri(Key.OriginType);
		InvokeId = bucket.GetInvokeId(Key.InvokeId);
		Data = bucket.GetDataModelValue(Key.Data);
		IoProcessorData = bucket.GetDataModelValue(Key.RouterEventData).AsNullableList();
		DelayMs = bucket.GetInt32(Key.DelayMs);
		TargetType = bucket.GetFullUri(Key.TargetType);
		Target = bucket.GetFullUri(Key.Target);

		FireOn = bucket.GetDateTime(Key.FireOn);
	}

	public int RefId { get; set; }

	public DateTime FireOn { get; }

#region Interface IStoreSupport

	public void Store(Bucket bucket)
	{
		bucket.Add(Key.TypeInfo, TypeInfo.ScheduledEvent);
		bucket.AddServiceId(Key.SenderServiceId, SenderServiceId);
		bucket.AddServiceId(Key.TargetServiceId, TargetServiceId);
		bucket.AddDataModelValue(Key.RouterEventData, IoProcessorData);
		bucket.Add(Key.DelayMs, DelayMs);
		bucket.Add(Key.TargetType, TargetType);
		bucket.Add(Key.Target, Target);
		bucket.AddEventName(Key.Name, Name);
		bucket.Add(Key.Type, Type);
		bucket.AddId(Key.SendId, SendId);
		bucket.Add(Key.Origin, Origin);
		bucket.Add(Key.OriginType, OriginType);
		bucket.AddId(Key.InvokeId, InvokeId);
		bucket.AddDataModelValue(Key.Data, Data);

		bucket.Add(Key.FireOn, FireOn);
	}

#endregion
}
