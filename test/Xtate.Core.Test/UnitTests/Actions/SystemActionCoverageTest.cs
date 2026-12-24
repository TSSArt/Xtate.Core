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
using System.Xml;
using Xtate.Actions.System;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachine.Validator;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;
using MonitoredTask = Xtate.TaskMonitor.Services.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.Actions;

[TestClass]
public class SystemActionCoverageTest
{
	[TestMethod]
	public void StartActionValidatesAttributesAndExposesValueAndLocationDescriptors()
	{
		var missingErrors = new ErrorCollector<StartAction>();
		_ = CreateStart(xml: "<start />", missingErrors);
		Assert.HasCount(expected: 1, missingErrors.Messages);

		var conflictingErrors = new ErrorCollector<StartAction>();
		_ = CreateStart(xml: "<start url='child.scxml' urlExpr='expr' sessionId='' sessionIdExpr='sessionExpr' />", conflictingErrors);
		Assert.HasCount(expected: 3, conflictingErrors.Messages);

		var invalidErrors = new ErrorCollector<StartAction>();
		_ = CreateStart(xml: "<start url='http://[invalid' />", invalidErrors);
		Assert.HasCount(expected: 1, invalidErrors.Messages);

		var validErrors = new ErrorCollector<StartAction>();
		var action = CreateStart(xml: "<start url='child.scxml' sessionId='child-session' sessionIdLocation='result' permissions='All' />", validErrors);
		IAction contract = action;
		var values = contract.GetValues().ToArray();
		var locations = contract.GetLocations().ToArray();

		Assert.IsEmpty(validErrors.Messages);
		Assert.HasCount(expected: 2, values);
		Assert.IsNull(values[0].Expression);
		Assert.IsNull(values[1].Expression);
		Assert.HasCount(expected: 1, locations);
	}

	[TestMethod]
	public async Task StartActionResolvesLocationRoutesSecurityAndAssignsSessionId()
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		var starts = new List<(StateMachineClass StateMachine, SecurityContext SecurityContext)>();
		scopeManager
			.Setup(static manager => manager.Start(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
			.Callback<StateMachineClass, SecurityContext>((stateMachine, securityContext) => starts.Add((stateMachine, securityContext)))
			.Returns(new ValueTask<StateMachineResult>(new StateMachineResult(Task.FromResult(DataModelValue.Undefined))));
		var taskMonitor = new MonitoredTask { Logger = null! };
		var baseLocation = new Uri("https://example.test/machines/root.scxml");
		var assignedLocation = new CapturingLocationEvaluator();
		var trusted = CreateStart(
			xml: "<start url='child.scxml' sessionId='child-session' sessionIdLocation='result' permissions='All' />",
			new ErrorCollector<StartAction>(), baseLocation, scopeManager.Object, taskMonitor);
		((IAction)trusted).GetLocations().Single().SetEvaluator(assignedLocation);

		await ((IAction)trusted).Execute();

		var untrusted = CreateStart(xml: "<start url='other.scxml' />", new ErrorCollector<StartAction>(), baseLocation, scopeManager.Object, taskMonitor);
		await ((IAction)untrusted).Execute();

		var named = CreateStart(
			xml: "<start url='other.scxml' permissions=' RunIoBoundTasks  SendEventsToSessions ' />", new ErrorCollector<StartAction>(), baseLocation, scopeManager.Object, taskMonitor);
		await ((IAction)named).Execute();

		Assert.HasCount(expected: 3, starts);
		Assert.AreEqual(SecurityPermissions.All, starts[0].SecurityContext.Permissions);
		Assert.AreEqual(SecurityContext.Restricted.Permissions, starts[1].SecurityContext.Permissions, message: "restricted when nothing is asked");
		Assert.AreEqual(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions, starts[2].SecurityContext.Permissions);

		// A state machine without the permission starts nothing.
		var denied = CreateStart(xml: "<start url='other.scxml' />", new ErrorCollector<StartAction>(), baseLocation, scopeManager.Object, taskMonitor, SecurityContext.Standard);
		await Assert.ThrowsExactlyAsync<StateMachineSecurityException>(async () => await ((IAction)denied).Execute());
		Assert.HasCount(expected: 3, starts);
		Assert.AreEqual(new Uri("https://example.test/machines/child.scxml"), ((IStateMachineLocation)starts[0].StateMachine).Location);
		Assert.AreEqual(new Uri("https://example.test/machines/other.scxml"), ((IStateMachineLocation)starts[1].StateMachine).Location);
		Assert.AreEqual(expected: "child-session", starts[0].StateMachine.SessionId.ToString());
		Assert.IsFalse(string.IsNullOrEmpty(starts[1].StateMachine.SessionId.ToString()));
		Assert.AreEqual(expected: "child-session", DataModelValue.FromObject(assignedLocation.Value!.ToObject()).AsString());
	}

	[TestMethod]
	[DataRow("Everything")]
	[DataRow("RunIoBoundTasks,StartStateMachines")]
	[DataRow("RunIoBoundTasks 32")]
	[DataRow("-1")]
	public void StartActionReportsAPermissionsAttributeThatNamesNoPermission(string permissions)
	{
		var errors = new ErrorCollector<StartAction>();

		CreateStart($"<start url='child.scxml' permissions='{permissions}' />", errors);

		Assert.HasCount(expected: 1, errors.Messages);
		Assert.Contains(permissions, errors.Messages[0]);
	}

	[TestMethod]
	public async Task StartActionGivesTheStartedMachineTheHostDataOfTheStarter()
	{
		var started = new List<StateMachineClass>();
		var scopeManager = CreateCapturingScopeManager(started);
		var hostData = CreateObject(("instanceId", "instance-1"), ("tenant", "acme"));

		var action = CreateStart(
			xml: "<start url='child.scxml' />", new ErrorCollector<StartAction>(), new Uri("https://example.test/root.scxml"), scopeManager,
			new MonitoredTask { Logger = null! }, hostData: hostData);

		await ((IAction)action).Execute();

		var inherited = ((IStateMachineHostData)started.Single()).HostData;
		Assert.AreEqual(expected: "instance-1", inherited["instanceId"].AsString());
		Assert.AreEqual(expected: "acme", inherited["tenant"].AsString());
		Assert.AreEqual(DataModelAccess.Constant, inherited.AsList().Access, message: "the started machine cannot change its host data");
	}

	[TestMethod]
	public async Task StartActionHostDataExprReplacesTheNamedKeysAndKeepsTheOthers()
	{
		var started = new List<StateMachineClass>();
		var scopeManager = CreateCapturingScopeManager(started);

		var action = CreateStart(
			xml: "<start url='child.scxml' hostDataExpr='data' />", new ErrorCollector<StartAction>(), new Uri("https://example.test/root.scxml"), scopeManager,
			new MonitoredTask { Logger = null! }, hostData: CreateObject(("instanceId", "system"), ("tenant", "acme")));
		var values = ((IAction)action).GetValues().ToArray();
		Assert.HasCount(expected: 2, values);
		Assert.AreEqual(expected: "data", values[1].Expression);
		values[1].SetEvaluator(new ObjectEvaluator(CreateObject(("instanceId", "instance-1"))));

		await ((IAction)action).Execute();

		var hostData = ((IStateMachineHostData)started.Single()).HostData;
		Assert.AreEqual(expected: "instance-1", hostData["instanceId"].AsString());
		Assert.AreEqual(expected: "acme", hostData["tenant"].AsString());
	}

	[TestMethod]
	public async Task StartActionHostDataExprNeedsThePermission()
	{
		var started = new List<StateMachineClass>();
		var scopeManager = CreateCapturingScopeManager(started);
		var securityContext = SecurityContext.Create(SecurityPermissions.StartStateMachines | SecurityPermissions.RunIoBoundTasks);

		var action = CreateStart(
			xml: "<start url='child.scxml' hostDataExpr='data' />", new ErrorCollector<StartAction>(), new Uri("https://example.test/root.scxml"), scopeManager,
			new MonitoredTask { Logger = null! }, securityContext, CreateObject(("instanceId", "system")));
		((IAction)action).GetValues().ToArray()[1].SetEvaluator(new ObjectEvaluator(CreateObject(("instanceId", "forged"))));

		await Assert.ThrowsExactlyAsync<StateMachineSecurityException>(async () => await ((IAction)action).Execute());

		Assert.IsEmpty(started);
	}

	[TestMethod]
	public async Task StartActionHostDataExprThatIsNotAnObjectFails()
	{
		var started = new List<StateMachineClass>();
		var scopeManager = CreateCapturingScopeManager(started);

		var action = CreateStart(
			xml: "<start url='child.scxml' hostDataExpr='data' />", new ErrorCollector<StartAction>(), new Uri("https://example.test/root.scxml"), scopeManager,
			new MonitoredTask { Logger = null! });
		((IAction)action).GetValues().ToArray()[1].SetEvaluator(new ObjectEvaluator("text"));

		await Assert.ThrowsExactlyAsync<ProcessorException>(async () => await ((IAction)action).Execute());

		Assert.IsEmpty(started);
	}

	private static IStateMachineScopeManager CreateCapturingScopeManager(List<StateMachineClass> started)
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		scopeManager.Setup(static manager => manager.Start(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
					.Callback<StateMachineClass, SecurityContext>((stateMachine, _) => started.Add(stateMachine))
					.Returns(new ValueTask<StateMachineResult>(new StateMachineResult(Task.FromResult(DataModelValue.Undefined))));

		return scopeManager.Object;
	}

	private static DataModelValue CreateObject(params (string Key, string Value)[] items)
	{
		var list = new DataModelList();

		foreach (var (key, value) in items)
		{
			list.Add(key, value);
		}

		return list;
	}

	[TestMethod]
	public async Task StartActionWithEmptyPermissionsStartsAMachineWithNone()
	{
		var scopeManager = new Mock<IStateMachineScopeManager>();
		SecurityContext? started = null;
		scopeManager.Setup(static manager => manager.Start(It.IsAny<StateMachineClass>(), It.IsAny<SecurityContext>()))
					.Callback<StateMachineClass, SecurityContext>((_, securityContext) => started = securityContext)
					.Returns(new ValueTask<StateMachineResult>(new StateMachineResult(Task.FromResult(DataModelValue.Undefined))));

		var action = CreateStart(
			xml: "<start url='child.scxml' permissions='' />", new ErrorCollector<StartAction>(), new Uri("https://example.test/root.scxml"), scopeManager.Object,
			new MonitoredTask { Logger = null! });

		await ((IAction)action).Execute();

		Assert.AreSame(SecurityContext.NoAccess, started);
	}

	[TestMethod]
	public async Task DestroyActionNeedsThePermission()
	{
		var scopeManager = new Mock<IStateMachineScopeManager>(MockBehavior.Strict);

		foreach (var securityContext in new[] { SecurityContext.Restricted, SecurityContext.Standard })
		{
			var denied = CreateDestroy(xml: "<destroy sessionId='victim' />", new ErrorCollector<DestroyAction>(), scopeManager.Object, new MonitoredTask { Logger = null! }, securityContext);

			await Assert.ThrowsExactlyAsync<StateMachineSecurityException>(async () => await ((IAction)denied).Execute());
		}
	}

	[TestMethod]
	public async Task StartActionRejectsInvalidLocationAndEmptyEvaluatedSessionAtExecution()
	{
		var invalidLocation = CreateStart(xml: "<start url='http://[invalid' />", new ErrorCollector<StartAction>());
		var emptySession = CreateStart(xml: "<start url='child.scxml' sessionId='' />", new ErrorCollector<StartAction>());

		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () => await ((IAction)invalidLocation).Execute());
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () => await ((IAction)emptySession).Execute());
	}

	[TestMethod]
	public async Task DestroyActionValidatesDescriptorsDestroysLiteralSessionAndRejectsEmptySession()
	{
		var missingErrors = new ErrorCollector<DestroyAction>();
		_ = CreateDestroy(xml: "<destroy />", missingErrors);
		Assert.HasCount(expected: 1, missingErrors.Messages);

		var conflictErrors = new ErrorCollector<DestroyAction>();
		_ = CreateDestroy(xml: "<destroy sessionId='' sessionIdExpr='expr' />", conflictErrors);
		Assert.HasCount(expected: 2, conflictErrors.Messages);

		var scopeManager = new Mock<IStateMachineScopeManager>();
		SessionId? destroyed = null;
		scopeManager.Setup(static value => value.Destroy(It.IsAny<SessionId>(), null))
				  .Callback<SessionId, Exception?>((sessionId, _) => destroyed = sessionId)
				  .Returns(ValueTask.CompletedTask);
		var action = CreateDestroy(
			xml: "<destroy sessionId='child-session' />", new ErrorCollector<DestroyAction>(), scopeManager.Object,
			new MonitoredTask { Logger = null! });

		Assert.HasCount(expected: 1, [.. ((IAction)action).GetValues()]);
		Assert.IsEmpty(((IAction)action).GetLocations());
		await ((IAction)action).Execute();
		Assert.AreEqual(expected: "child-session", destroyed!.ToString());

		var empty = CreateDestroy(xml: "<destroy sessionId='' />", new ErrorCollector<DestroyAction>());
		await Assert.ThrowsExactlyAsync<ProcessorException>([ExcludeFromCodeCoverage] async () => await ((IAction)empty).Execute());
	}

	[TestMethod]
	public void StartActionPreservesSessionIdLocationExpression()
	{
		// Current product defect: StartAction should pass sessionIdLocation to its Location constructor.
		var action = CreateStart(xml: "<start url='child.scxml' sessionIdLocation='result.location' />", new ErrorCollector<StartAction>());

		Assert.AreEqual(expected: "result.location", ((IAction)action).GetLocations().Single().Expression);
	}

	private static StartAction CreateStart(string xml,
										   ErrorCollector<StartAction> errors,
										   Uri? location = null,
										   IStateMachineScopeManager? scopeManager = null,
										   ITaskMonitor? taskMonitor = null,
										   SecurityContext? securityContext = null,
										   DataModelValue hostData = default)
	{
		using var reader = CreateReader(xml);

		return new StartAction(reader, errors)
			   {
				   Logger = () => new ValueTask<ILogger<StartAction>>(Mock.Of<ILogger<StartAction>>()),
				   DisposeToken = default,
				   StateMachineHostData = new StateMachineHostData(hostData),
				   TaskMonitor = taskMonitor is null ? null! : () => new ValueTask<ITaskMonitor>(taskMonitor),
				   StateMachineLocation = location is null ? null! : new StateMachineLocation(location),
				   StateMachineScopeManager = scopeManager is null ? null! : () => new ValueTask<IStateMachineScopeManager>(scopeManager),
				   SecurityContext = securityContext ?? SecurityContext.FullAccess
			   };
	}

	private static DestroyAction CreateDestroy(string xml,
											   ErrorCollector<DestroyAction> errors,
											   IStateMachineScopeManager? scopeManager = null,
											   ITaskMonitor? taskMonitor = null,
											   SecurityContext? securityContext = null)
	{
		using var reader = CreateReader(xml);

		return new DestroyAction(reader, errors)
			   {
				   Logger = () => new ValueTask<ILogger<DestroyAction>>(Mock.Of<ILogger<DestroyAction>>()),
				   SecurityContext = securityContext ?? SecurityContext.FullAccess,
				   DisposeToken = default,
				   TaskMonitor = taskMonitor is null ? null! : () => new ValueTask<ITaskMonitor>(taskMonitor),
				   StateMachineScopeManager = scopeManager is null ? null! : () => new ValueTask<IStateMachineScopeManager>(scopeManager)
			   };
	}

	private static XmlReader CreateReader(string xml)
	{
		var reader = XmlReader.Create(new StringReader(xml));
		reader.MoveToContent();

		return reader;
	}

	private sealed class ErrorCollector<T> : IErrorProcessorService<T>
	{
		public List<string> Messages { get; } = [];

	#region Interface IErrorProcessorService<T>

		public void AddError(object? entity, string message, Exception? exception = null) => Messages.Add(message);

	#endregion
	}

	private sealed class StateMachineHostData(DataModelValue hostData) : IStateMachineHostData
	{
	#region Interface IStateMachineHostData

		public DataModelValue HostData { get; } = hostData;

	#endregion
	}

	private sealed class ObjectEvaluator(DataModelValue value) : IObjectEvaluator
	{
	#region Interface IObjectEvaluator

		public ValueTask<IObject> EvaluateObject() => new(value);

	#endregion
	}

	private sealed class StateMachineLocation(Uri location) : IStateMachineLocation
	{
	#region Interface IStateMachineLocation

		public Uri? Location { get; } = location;

	#endregion
	}

	private sealed class CapturingLocationEvaluator : ILocationEvaluator
	{
		public IObject? Value { get; private set; }

	#region Interface ILocationEvaluator

		public ValueTask SetValue(IObject value)
		{
			Value = value;

			return ValueTask.CompletedTask;
		}

		[ExcludeFromCodeCoverage]
		public ValueTask<IObject> GetValue() => new(Value ?? DataModelValue.Undefined);

		[ExcludeFromCodeCoverage]
		public ValueTask<string> GetName() => new("result");

	#endregion
	}
}
