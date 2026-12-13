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
using Xtate.Class;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Extensions;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
using Xtate.StateMachineHost;
using Xtate.TaskMonitor;

namespace Xtate.Actions.System;

public class StartAction : AsyncAction
{
	public class Provider() : ActionProvider<StartAction>(ns: "http://xtate.net/scxml/system", name: "start");

	private const int StartEventId = 18001;

	private readonly ObjectValue? _hostDataValue;

	private readonly SecurityContext _requested = SecurityContext.Restricted;

	private readonly Location? _sessionIdLocation;

	private readonly StringValue? _sessionIdValue;

	private readonly StringValue _urlValue;

	public StartAction(XmlReader xmlReader, IErrorProcessorService<StartAction> errorProcessorService)
	{
		var url = xmlReader.GetAttribute("url");
		var urlExpression = xmlReader.GetAttribute("urlExpr");
		var sessionId = xmlReader.GetAttribute("sessionId");
		var sessionIdExpression = xmlReader.GetAttribute("sessionIdExpr");
		var sessionIdLocation = xmlReader.GetAttribute("sessionIdLocation");
		var hostDataExpression = xmlReader.GetAttribute("hostDataExpr");

		if (url is null && urlExpression is null)
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_AtLeastOneUrlMustBeSpecified);
		}

		if (url is not null && urlExpression is not null)
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_UrlAndUrlExprAttributesShouldNotBeAssignedInStartElement);
		}

		if (url is not null && !Uri.TryCreate(url, UriKind.RelativeOrAbsolute, out _))
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_UrlHasInvalidURIFormat);
		}

		_urlValue = new StringValue(urlExpression, url);

		if (sessionId is { Length: 0 })
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_SessionIdCouldNotBeEmpty);
		}

		if (sessionId is not null && sessionIdExpression is not null)
		{
			errorProcessorService.AddError(this, Resources.ErrorMessage_SessionIdAndSessionIdExprAttributesShouldNotBeAssignedInStartElement);
		}

		if (sessionId is not null || sessionIdExpression is not null)
		{
			_sessionIdValue = new StringValue(sessionIdExpression, sessionId);
		}

		if (sessionIdLocation is not null)
		{
			_sessionIdLocation = new Location(sessionIdLocation);
		}

		// hostDataExpr: an object whose keys replace the ones of the host data the started machine inherits from this one.
		// It needs SecurityPermissions.SetHostData; without the attribute the started machine inherits the host data unchanged.
		if (hostDataExpression is not null)
		{
			_hostDataValue = new ObjectValue(hostDataExpression);
		}

		// permissions: the names of SecurityPermissions the started machine is asked to have, separated by spaces ("All" for
		// every one). Without the attribute the machine is restricted (SecurityContext.Restricted). It never gets more than
		// the machine that starts it has.
		if (xmlReader.GetAttribute("permissions") is { } permissions)
		{
			if (TryParsePermissions(permissions, out var value))
			{
				_requested = SecurityContext.Create(value);
			}
			else
			{
				errorProcessorService.AddError(this, Res.Format(Resources.ErrorMessage_PermissionsHasUnknownName, permissions));
			}
		}
	}

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

	public required Deferred<ILogger<StartAction>> Logger { private get; [SetByIoC] init; }

	public required Deferred<ITaskMonitor> TaskMonitor { private get; [SetByIoC] init; }

	public required IStateMachineLocation StateMachineLocation { private get; [SetByIoC] init; }

	/// <summary>The host data of the state machine that executes the action: the started machine inherits it.</summary>
	public required IStateMachineHostData StateMachineHostData { private get; [SetByIoC] init; }

	public required Deferred<IStateMachineScopeManager> StateMachineScopeManager { private get; [SetByIoC] init; }

	/// <summary>The security context of the state machine that executes the action.</summary>
	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

	private static bool TryParsePermissions(string names, out SecurityPermissions permissions)
	{
		permissions = SecurityPermissions.None;

		foreach (var name in names.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
		{
			// Names only: Enum.TryParse takes numbers and lists as well.
			if (!char.IsLetter(name[0]) || name.IndexOf(',') >= 0 || !Enum.TryParse<SecurityPermissions>(name, out var permission))
			{
				return false;
			}

			permissions |= permission;
		}

		return true;
	}

	protected override IEnumerable<Location> GetLocations()
	{
		if (_sessionIdLocation is not null)
		{
			yield return _sessionIdLocation;
		}
	}

	protected override IEnumerable<Value> GetValues()
	{
		yield return _urlValue;

		if (_sessionIdValue is not null)
		{
			yield return _sessionIdValue;
		}

		if (_hostDataValue is not null)
		{
			yield return _hostDataValue;
		}
	}

	protected override async ValueTask Execute()
	{
		var sessionId = await GetSessionId().ConfigureAwait(false);
		var location = await GetLocation().ConfigureAwait(false);
		var securityContext = SecurityContext.CreateForStartedStateMachine(_requested);
		var hostData = await GetHostData().ConfigureAwait(false);

		// What the starter does not have itself is removed from the request without a word to the started machine, which fails later.
		var removed = _requested.Permissions & ~securityContext.Permissions;

		var logger = await Logger().ConfigureAwait(false);

		await logger.Write(
						removed != SecurityPermissions.None ? Level.Warning : Level.Info,
						StartEventId,
						$@"State machine asks to start another one. StartedSessionId: [{sessionId:@startedSessionId}], Location: [{location.ToLogString():@location}], Requested: [{_requested.Permissions:@requested}], Granted: [{securityContext.Permissions:@granted}], Removed: [{removed:@removed}], HostDataReplaced: [{_hostDataValue is not null:@hostDataReplaced}]")
					.ConfigureAwait(false);

		var locationStateMachine = new LocationStateMachine(StateMachineLocation.Location, location) { SessionId = sessionId, HostData = hostData };

		var taskMonitor = await TaskMonitor().ConfigureAwait(false);
		var stateMachineScopeManager = await StateMachineScopeManager().ConfigureAwait(false);
		await stateMachineScopeManager.Start(locationStateMachine, securityContext).WaitAsync(taskMonitor, DisposeToken).ConfigureAwait(false);

		if (_sessionIdLocation is not null)
		{
			await _sessionIdLocation.SetValue(sessionId).ConfigureAwait(false);
		}
	}

	private async ValueTask<DataModelValue> GetHostData()
	{
		if (_hostDataValue is null)
		{
			return StateMachineHostData.HostData;
		}

		SecurityContext.Demand(SecurityPermissions.SetHostData);

		var values = await _hostDataValue.GetValue().ConfigureAwait(false);

		try
		{
			return Interpreter.StateMachineHostData.Combine(StateMachineHostData.HostData, values);
		}
		catch (ArgumentException ex)
		{
			throw new ProcessorException(ex.Message, ex);
		}
	}

	private async ValueTask<Uri> GetLocation()
	{
		var url = await _urlValue.GetValue().ConfigureAwait(false);

		if (Uri.TryCreate(url, UriKind.RelativeOrAbsolute, out var uri))
		{
			return uri;
		}

		throw new ProcessorException(Resources.Exception_StartActionExecuteSourceNotSpecified);
	}

	private async ValueTask<SessionId> GetSessionId()
	{
		if (_sessionIdValue is null)
		{
			return SessionId.New();
		}

		var sessionId = await _sessionIdValue.GetValue().ConfigureAwait(false);

		if (string.IsNullOrEmpty(sessionId))
		{
			throw new ProcessorException(Resources.Exception_SessionIdCouldNotBeEmpty);
		}

		return SessionId.FromString(sessionId);
	}
}
