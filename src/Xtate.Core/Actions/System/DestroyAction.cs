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

using System.Xml;
using Xtate.DataModel.Services;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Actions.System;

public class DestroyAction : AsyncAction
{
	public class Provider() : ActionProvider<DestroyAction>(ns: "http://xtate.net/scxml/system", name: "destroy");

	private const int DestroyEventId = 18101;

	private readonly StringValue _sessionIdValue;

	public DestroyAction(XmlReader xmlReader, IErrorProcessorService<DestroyAction> errorProcessorService)
	{
		var sessionId = xmlReader.GetAttribute("sessionId");
		var sessionIdExpression = xmlReader.GetAttribute("sessionIdExpr");

		if (sessionId is { Length: 0 })
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_SessionIdCouldNotBeEmpty);
		}

		if (sessionId is not null && sessionIdExpression is not null)
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_SessionIdAndSessionIdExprAttributesShouldNotBeAssignedInStartElement);
		}

		if (sessionId is null && sessionIdExpression is null)
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_SessionIdOrSessionIdExprMustBeSpecified);
		}

		_sessionIdValue = new StringValue(sessionIdExpression, sessionId);
	}

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

	public required Deferred<ILogger<DestroyAction>> Logger { private get; [SetByIoC] init; }

	public required Deferred<ITaskMonitor> TaskMonitor { private get; [SetByIoC] init; }

	public required Deferred<IStateMachineScopeManager> StateMachineScopeManager { private get; [SetByIoC] init; }

	/// <summary>The security context of the state machine that executes the action.</summary>
	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

	protected override IEnumerable<Value> GetValues()
	{
		yield return _sessionIdValue;
	}

	protected override async ValueTask Execute()
	{
		SecurityContext.Demand(SecurityPermissions.DestroyStateMachines);

		var sessionId = await GetSessionId().ConfigureAwait(false);

		// The session of the machine that asks is added by the logger; the destroyed machine does not know who asked.
		var logger = await Logger().ConfigureAwait(false);

		await logger.Write(Level.Info, DestroyEventId, $@"State machine asks to destroy another one. DestroyedSessionId: [{sessionId:@destroyedSessionId}]").ConfigureAwait(false);

		var taskMonitor = await TaskMonitor().ConfigureAwait(false);
		var stateMachineScopeManager = await StateMachineScopeManager().ConfigureAwait(false);
		await stateMachineScopeManager.Destroy(sessionId).WaitAsync(taskMonitor, DisposeToken).ConfigureAwait(false);
	}

	private async ValueTask<SessionId> GetSessionId()
	{
		var sessionId = await _sessionIdValue.GetValue().ConfigureAwait(false);

		if (string.IsNullOrEmpty(sessionId))
		{
			throw new ProcessorException(Resources.Exception_SessionIdCouldNotBeEmpty);
		}

		return SessionId.FromString(sessionId);
	}
}
