// Copyright © 2019-2027 Sergii Artemenko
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
using System.Xml;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.ExternalServices;
using Xtate.Interpreter;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Scxml;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.TaskMonitor;

namespace Xtate.StateMachineHost.Services;

[InstantiatedByIoC]
public class StateMachineExternalService : ExternalServiceBase, IEventDispatcher, IDisposable, IAsyncDisposable
{
	[InstantiatedByIoC]
	public class Provider() : ExternalServiceProviderBase<StateMachineExternalService>(Const.ScxmlServiceTypeId, Const.ScxmlServiceAliasTypeId);

	/// <summary>
	///     The invoke type <c>scxml.restricted</c>: the same service, but the invoked state machine runs with
	///     <see cref="SecurityContext.Restricted" /> at most. A state machine uses it to run a document it trusts less than
	///     itself: with <c>scxml</c> the invoked machine has everything the invoking one has.
	/// </summary>
	[InstantiatedByIoC]
	public class RestrictedProvider() : ExternalServiceProviderBase<StateMachineExternalService>(Const.ScxmlRestrictedServiceTypeId, Const.ScxmlRestrictedServiceAliasTypeId);

	private const int DispatchDroppedEventId = 14401;

	private bool _disposed;

	public required ILogger<StateMachineExternalService> LoggerBase { private get; [SetByIoC] init; }

	public InvokeId InvokeId { get; private init; } = null!;

	public SessionId SessionId { get; private init; } = null!;

	public required Deferred<IStateMachineScopeManager> StateMachineScopeManager { private get; [SetByIoC] init; }

	public required IStateMachineLocation StateMachineLocation { private get; [SetByIoC] init; }

	public required IStateMachineDispatcher StateMachineDispatcher { private get; [SetByIoC] init; }

	public required IStateMachineSessionId ParentStateMachineSessionId { private get; [SetByIoC] init; }

	/// <summary>The host data of the machine that invokes: the invoked machine inherits it.</summary>
	public required IStateMachineHostData ParentStateMachineHostData { private get; [SetByIoC] init; }

	/// <summary>The invoke data of the machine that invokes: the invoked machine starts with a copy of them.</summary>
	public required IStateMachineInvokeData ParentStateMachineInvokeData { private get; [SetByIoC] init; }

	/// <summary>The runtime data of the machine that invokes: the invoked machine works on the same object.</summary>
	public required IStateMachineRuntimeData ParentStateMachineRuntimeData { protected get; [SetByIoC] init; }

	public SessionId ParentSessionId => ParentStateMachineSessionId.SessionId;

	/// <summary>The root of the tree of the machine that invokes: the invoked machine is in the same tree.</summary>
	protected SessionId RootSessionId => ParentStateMachineSessionId.RootSessionId;

	public FullUri Type => ExternalServiceType.Type;

	[SetByIoC]
	public required IExternalServiceInvokeId ExternalServiceInvokeId
	{
		init
		{
			InvokeId = value.InvokeId;
			SessionId = new InvokeSessionId(InvokeId.UniqueId);
		}
	}

	public required IExternalServiceType ExternalServiceType { private get; [SetByIoC] init; }

	public required ITaskMonitor TaskMonitor { private get; [SetByIoC] init; }

	/// <summary>The security context of the invoking state machine.</summary>
	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await DisposeAsyncCore().ConfigureAwait(false);

		Dispose(false);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		Dispose(true);

		GC.SuppressFinalize(this);
	}

#endregion

#region Interface IEventDispatcher

	public async ValueTask Dispatch(IIncomingEvent incomingEvent, CancellationToken token)
	{
		if (!_disposed)
		{
			using var combinedToken = CancellationTokenSource.CreateLinkedTokenSource(token, DestroyToken);

			await StateMachineDispatcher.Dispatch(SessionId, incomingEvent, combinedToken.Token).ConfigureAwait(false);
		}
		else
		{
			await LoggerBase.Write(
								Level.Debug,
								DispatchDroppedEventId,
								$@"The invoked state machine is gone, the event is dropped. InvokeId: [{InvokeId:@invokeId}], SessionId: [{SessionId:@sessionId}], EventName: [{incomingEvent.Name:@eventName}]")
							.ConfigureAwait(false);
		}
	}

#endregion

	/// <summary>
	///     The security context of the invoked state machine: the one of the invoking machine, narrowed to
	///     <see cref="SecurityContext.Restricted" /> when the invoke asks for it by its type
	///     (<see cref="RestrictedProvider" />). It depends on the type alone, so it is the same when the invoke is
	///     resumed.
	/// </summary>
	protected virtual SecurityContext GetInvokedSecurityContext() =>
		Type == Const.ScxmlRestrictedServiceTypeId || Type == Const.ScxmlRestrictedServiceAliasTypeId ? SecurityContext.Restrict(SecurityContext.Restricted) : SecurityContext;

	protected virtual StateMachineClass GetInvokedStateMachineClass()
	{
		StateMachineClass? stateMachineClass = null;

		if ((RawContent is { } rawContent ? GetTextContent(rawContent) : Content.AsStringOrDefault()) is { } scxml)
		{
			stateMachineClass = new ScxmlStringInvokedStateMachine(scxml)
								{
									SessionId = SessionId,
									ParentSessionId = ParentSessionId,
									RootSessionId = RootSessionId,
									InvokeId = InvokeId,
									Type = Type,
									Location = StateMachineLocation.Location!,
									Arguments = Parameters,
									HostData = ParentStateMachineHostData.HostData,
									InvokeData = ParentStateMachineInvokeData.InvokeData,
									RuntimeData = ParentStateMachineRuntimeData
								};
		}

		if (Source is not null)
		{
			stateMachineClass = new LocationInvokedStateMachine(StateMachineLocation.Location, Source)
								{
									SessionId = SessionId,
									ParentSessionId = ParentSessionId,
									RootSessionId = RootSessionId,
									InvokeId = InvokeId,
									Type = Type,
									Arguments = Parameters,
									HostData = ParentStateMachineHostData.HostData,
									InvokeData = ParentStateMachineInvokeData.InvokeData,
									RuntimeData = ParentStateMachineRuntimeData
								};
		}

		Infra.NotNull(stateMachineClass);

		return stateMachineClass;
	}

	// <content> holds raw inner XML. A child written as escaped text or in a CDATA section is text in that markup: decode it.
	// Markup with an element (an inline <scxml>) is used as is.
	private static string GetTextContent(string rawContent)
	{
		if (rawContent.IndexOf('&') < 0 && rawContent.IndexOf(value: @"<![CDATA[", StringComparison.Ordinal) < 0)
		{
			return rawContent;
		}

		var settings = new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit };
		using var reader = XmlReader.Create(new StringReader(rawContent), settings);
		var text = string.Empty;

		while (reader.Read())
		{
			switch (reader.NodeType)
			{
				case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
					text += reader.Value;

					break;

				case XmlNodeType.Comment or XmlNodeType.ProcessingInstruction:
					break;

				default:
					return rawContent;
			}
		}

		return text;
	}

	/// <summary>
	///     Runs the invoked state machine to its end. Once the invoke is given up, nobody waits for the result: a requested
	///     destroy that comes then is the cancellation of the invoke, not a failure to report.
	/// </summary>
	protected override async ValueTask<DataModelValue> Execute()
	{
		var stateMachineScopeManager = await StateMachineScopeManager().ConfigureAwait(false);

		try
		{
			return await stateMachineScopeManager.Execute(GetInvokedStateMachineClass(), GetInvokedSecurityContext()).ConfigureAwait(false);
		}
		catch (StateMachineDestroyedException ex) when (ex.IsRequested && DestroyToken.IsCancellationRequested)
		{
			throw new OperationCanceledException(ex.Message, ex, DestroyToken);
		}
	}

	/// <summary>
	///     Destroys the invoked state machine with <paramref name="reason" /> and waits until it ended, so the whole tree ends
	///     with the reason. The disposal that follows has nothing left to do.
	/// </summary>
	public override async ValueTask Destroy(Exception? reason = null)
	{
		if (!_disposed)
		{
			_disposed = true;

			await StateMachineDispatcher.Destroy(SessionId, reason).ConfigureAwait(false);
		}
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing && !_disposed)
		{
			_disposed = true;

			StateMachineDispatcher.Destroy(SessionId, reason: null).Forget(TaskMonitor);
		}
	}

	protected virtual async ValueTask DisposeAsyncCore()
	{
		if (!_disposed)
		{
			_disposed = true;

			await StateMachineDispatcher.Destroy(SessionId, reason: null).ConfigureAwait(false);
		}
	}

	private sealed class InvokeSessionId(UniqueInvokeId uniqueInvokeId) : SessionId
	{
		protected override string GenerateId() => uniqueInvokeId.Value;

		public override int GetHashCode() => uniqueInvokeId.GetHashCode();
	}
}
