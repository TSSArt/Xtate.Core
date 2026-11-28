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

using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A state whose invoke ran and ended before a suspend starts that invoke again after the resume.
///     <c>StateMachineInterpreter.StartInvoke</c> asserts <c>invoke.CurrentInvokeId is null</c>; the restored
///     <c>InvokeNode</c> carried the id of the earlier run. Two causes: the cancel of an invoke removed it from the active
///     invokes without the persisting controller seeing it (<c>List.Remove</c> instead of <c>OrderedSet.Delete</c>), and
///     the
///     restore of the active invokes set the invoke id of every added invoke, also of one that was deleted later.
/// </summary>
[TestClass]
public class InvokeAfterResumeDefectTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="a">
								     <state id="a">
								       <invoke id="k" type="scxml">
								         <content><scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="f"><final id="f" /></scxml></content>
								       </invoke>
								       <transition event="done.invoke.k" target="b" />
								       <transition event="error" target="failed" />
								     </state>
								     <state id="b">
								       <onentry><log label="b" /></onentry>
								       <transition event="again" target="a" />
								       <transition event="finish" target="fin" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	/// <summary>
	///     The same, while another invoke stays active the whole time (a parallel region): the end of the first invoke is then
	///     persisted as a "deleted" record after its "added" one, instead of an empty set.
	/// </summary>
	private const string MachineWithAnotherActiveInvoke = """
														  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
														    <parallel id="p">
														      <state id="long">
														        <invoke id="l" type="scxml">
														          <content><scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="w"><state id="w" /></scxml></content>
														        </invoke>
														      </state>
														      <state id="r" initial="a">
														        <state id="a">
														          <invoke id="k" type="scxml">
														            <content><scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="f"><final id="f" /></scxml></content>
														          </invoke>
														          <transition event="done.invoke.k" target="b" />
														        </state>
														        <state id="b">
														          <onentry><log label="b" /></onentry>
														          <transition event="again" target="a" />
														        </state>
														      </state>
														      <transition event="finish" target="fin" />
														      <transition event="error" target="failed" />
														    </parallel>
														    <final id="fin"><onentry><log label="fin" /></onentry></final>
														    <final id="failed"><onentry><log label="failed" /></onentry></final>
														  </scxml>
														  """;

	[TestMethod]
	[DoNotParallelize]
	public Task StateStartsItsInvokeAgainAfterTheResume() => StartsItsInvokeAgainAfterTheResume(Machine, session: @"invoke-after-resume");

	[TestMethod]
	[DoNotParallelize]
	public Task StateStartsItsInvokeAgainAfterTheResume_WhileAnotherInvokeIsActive() =>
		StartsItsInvokeAgainAfterTheResume(MachineWithAnotherActiveInvoke, session: @"invoke-after-resume-other-active");

	private static async Task StartsItsInvokeAgainAfterTheResume(string machine, string session)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var labels = new Labels();
		var sessionId = SessionId.FromString(session);

		await using (var firstContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var scopeManager = await firstContainer.GetRequiredService<IStateMachineScopeManager>();
			var result = await scopeManager.Start(new ScxmlStringStateMachine(machine) { SessionId = sessionId }, SecurityContext.Standard);

			// In `b`: the invoke of `a` ran and ended.
			await labels.WaitFor(label: "b", count: 1);

			var suspendEventDispatcher = await firstContainer.GetRequiredService<SuspendEventDispatcher>();
			suspendEventDispatcher.Suspend(setSuspendRequestedFlag: true);

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
		}

		await using (var secondContainer = CreateContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await secondContainer.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var collection = await secondContainer.GetRequiredService<IStateMachineCollection>();

			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("again")) { Type = EventType.External }, CancellationToken.None);

			// `a` again: its invoke runs and ends, so the machine is in `b` once more.
			await labels.WaitFor(label: "b", count: 2);

			await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);

			await labels.WaitFor(label: "fin", count: 1);

			Assert.AreEqual(expected: 0, labels.Count("failed"));

			await host.Stop();
		}
	}

	/// <summary>Without a suspend the same machine starts the invoke twice.</summary>
	[TestMethod]
	public async Task StateStartsItsInvokeAgainWithoutASuspend()
	{
		var labels = new Labels();
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString("invoke-again-no-resume");

		await using var container = CreateContainer(storageProvider, persistenceOptions, labels);

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);

		await labels.WaitFor(label: "b", count: 1);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("again")) { Type = EventType.External }, CancellationToken.None);
		await labels.WaitFor(label: "b", count: 2);
		await collection.Dispatch(sessionId, new IncomingEvent(new EventEntity("finish")) { Type = EventType.External }, CancellationToken.None);

		await result.GetResult();

		Assert.AreEqual(expected: 1, labels.Count("fin"));
		Assert.AreEqual(expected: 0, labels.Count("failed"));
	}

	private static Container CreateContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);
																			 services.AddConstant<ILogController>(labels);
																		 });

	private sealed class Labels : ILogController
	{
		private readonly List<string> _labels = [];

	#region Interface ILogController

		public ValueTask Log(string? message, DataModelValue arguments)
		{
			lock (_labels)
			{
				_labels.Add(message ?? "");
			}

			return default;
		}

		public bool IsEnabled => true;

	#endregion

		public int Count(string label)
		{
			lock (_labels)
			{
				return _labels.Count(item => item == label);
			}
		}

		public async Task WaitFor(string label, int count)
		{
			var deadline = DateTime.UtcNow.AddSeconds(10);

			while (Count(label) < count)
			{
				if (DateTime.UtcNow > deadline)
				{
					lock (_labels)
					{
						throw new AssertFailedException($"No '{label}' #{count}. Labels: {string.Join(separator: ", ", _labels)}");
					}
				}

				await Task.Delay(millisecondsDelay: 10);
			}
		}
	}
}
