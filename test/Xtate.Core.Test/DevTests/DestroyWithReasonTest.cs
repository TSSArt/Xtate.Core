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

using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     Whoever destroys a machine can say why: the result of the machine is <see cref="StateMachineDestroyedException" />
///     with that reason as its inner exception. The machines it invoked end with the same reason.
/// </summary>
[TestClass]
public class DestroyWithReasonTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="idle">
								     <state id="idle"><onentry><log label="idle" /></onentry></state>
								   </scxml>
								   """;

	private const string Tree = """
								<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="parent">
								  <state id="parent">
								    <invoke type="scxml">
								      <content>
								        <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="child">
								          <state id="child">
								            <invoke type="scxml">
								              <content>
								                <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="grandchild">
								                  <state id="grandchild"><onentry><log label="grandchild" /></onentry></state>
								                </scxml>
								              </content>
								            </invoke>
								          </state>
								        </scxml>
								      </content>
								    </invoke>
								  </state>
								</scxml>
								""";

	private const string FailingParent = """
										 <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="parent">
										   <state id="parent">
										     <invoke type="scxml">
										       <content>
										         <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" initial="child">
										           <state id="child"><onentry><send event="ready" target="#_parent" /></onentry></state>
										         </scxml>
										       </content>
										     </invoke>
										     <transition event="ready"><raise event="error.unhandled" /></transition>
										   </state>
										 </scxml>
										 """;

	[TestMethod]
	public async Task TheResultOfADestroyedMachineCarriesTheReasonOfTheCaller()
	{
		var labels = new Labels();
		var sessionId = SessionId.FromString("destroy-with-reason");
		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogController>(labels));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: "idle", count: 1);
		var reason = new InvalidOperationException("the limit of the task is spent");

		await collection.Destroy(sessionId, reason);

		var destroyed = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		Assert.AreSame(reason, destroyed.InnerException);
	}

	[TestMethod]
	public async Task WithoutAReasonTheDestroyedMachineHasNoInnerException()
	{
		var labels = new Labels();
		var sessionId = SessionId.FromString("destroy-without-reason");
		await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogController>(labels));
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: "idle", count: 1);

		await collection.Destroy(sessionId, reason: null);

		var destroyed = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		Assert.IsNull(destroyed.InnerException);
	}

	[TestMethod]
	public async Task TheMachinesADestroyedMachineInvoked_EndWithTheSameReason()
	{
		var labels = new Labels();
		var invoked = new InvokedResults();
		var sessionId = SessionId.FromString("destroy-tree-with-reason");
		await using var container = CreateContainer(invoked, labels);
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var collection = await container.GetRequiredService<IStateMachineCollection>();
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Tree) { SessionId = sessionId }, SecurityContext.Standard);
		await labels.WaitFor(label: "grandchild", count: 1);
		var reason = new InvalidOperationException("the limit of the task is spent");

		await collection.Destroy(sessionId, reason);

		Assert.AreSame(reason, (await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult())).InnerException);
		Assert.HasCount(expected: 2, invoked.Results);

		foreach (var invokedResult in invoked.Results)
		{
			var destroyed = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await invokedResult.GetResult());
			Assert.AreSame(reason, destroyed.InnerException);
		}
	}

	[TestMethod]
	public async Task TheMachinesAMachineDestroyedByAnUnhandledErrorInvoked_EndWithThatError()
	{
		var invoked = new InvokedResults();
		await using var container = CreateContainer(invoked, new Labels());
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		var result = await scopeManager.Start(new ScxmlStringStateMachine(FailingParent), SecurityContext.Standard);

		var destroyed = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await result.GetResult());
		Assert.IsInstanceOfType<StateMachineUnhandledErrorException>(destroyed.InnerException);
		var child = await Assert.ThrowsExactlyAsync<StateMachineDestroyedException>(async () => await invoked.Results.Single().GetResult());
		Assert.AreSame(destroyed.InnerException, child.InnerException);

		// The parent failed by itself; the child was told to end, which is no failure of it.
		Assert.IsFalse(destroyed.IsRequested);
		Assert.IsTrue(child.IsRequested);
	}

	private static Container CreateContainer(InvokedResults invoked, Labels labels) =>
		Container.Create<StateMachineProcessorModule>(services =>
													  {
														  services.AddConstant<ILogController>(labels);
														  services.AddConstant(invoked);
														  services.AddSharedImplementation<RecordingScopeManager>(SharedWithin.Container).For<IStateMachineScopeManager>();
													  });

	private sealed class InvokedResults
	{
		public List<StateMachineResult> Results { get; } = [];
	}

	/// <summary>Keeps the results of the invoked machines, which only their invokes get otherwise.</summary>
	[InstantiatedByIoC]
	private sealed class RecordingScopeManager : StateMachineScopeManager
	{
		public required InvokedResults Invoked { private get; [SetByIoC] init; }

		protected override async ValueTask<StateMachineResult> Run(StateMachineClass stateMachineClass, SecurityContext securityContext)
		{
			var result = await base.Run(stateMachineClass, securityContext);

			if (stateMachineClass is IParentStateMachineSessionId)
			{
				lock (Invoked.Results)
				{
					Invoked.Results.Add(result);
				}
			}

			return result;
		}
	}
}
