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
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     An event for an invoked state machine goes through its invoke to its session. From the moment the invoke can be
///     reached, the session must be known, so the event waits for the machine instead of being lost: the session is
///     registered before anything on the way to the start of the machine waits, the directory the hosts share included.
/// </summary>
[TestClass]
public class InvokedMachineStartOrderTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
								     <state id="p">
								       <invoke id="c" type="scxml">
								         <content>
								           <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s1">
								             <state id="s1">
								               <transition event="work" target="s2" />
								             </state>
								             <state id="s2">
								               <onentry><log label="s2" /></onentry>
								               <transition event="next" target="f" />
								             </state>
								             <final id="f" />
								           </scxml>
								         </content>
								       </invoke>
								       <transition event="go"><send event="work" target="#_c" /></transition>
								       <transition event="next"><send event="next" target="#_c" /></transition>
								       <transition event="done.invoke.c" target="fin" />
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	[TestMethod]
	[DoNotParallelize]
	[Timeout(30000)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task InvokeOfStateMachine_IsReachableOnlyWhenTheSessionOfTheMachineIsKnown_AtStartAndAtResume(bool serviceAnswersLater)
	{
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString(@"invoked-machine-start-order");
		var labels = new Labels();

		await using var container = Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(services =>
																											 {
																												 services.AddConstant<IStorageProvider>(storageProvider);
																												 services.AddConstant(persistenceOptions);
																												 services.AddConstant<ILogController>(labels);
																												 new SharedServicesRecorder { AnswersLater = serviceAnswersLater }.AddTo(services);
																												 services.AddSharedImplementation<StartOrder>(SharedWithin.Container)
																														 .For<StateMachineCollection>()
																														 .For<IExternalServiceGlobalCollection>();
																											 });

		var host = await container.GetRequiredService<IPersistedStateMachineHost>();
		await host.Start();

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();
		var startOrder = (StartOrder)await container.GetRequiredService<StateMachineCollection>();
		var dispatcher = await container.GetRequiredService<IStateMachineDispatcher>();
		var trees = await container.GetRequiredService<IOnDemandStateMachineScopeManager>();

		// The invoke is started.
		var result = await scopeManager.Start(new ScxmlStringStateMachine(Machine) { SessionId = sessionId }, SecurityContext.Standard);
		await Send(dispatcher, sessionId, name: @"go");
		await labels.WaitFor(label: @"s2", count: 1);

		Assert.AreEqual(expected: 1, startOrder.ReachableInvokes);
		Assert.AreEqual(expected: 0, startOrder.InvokesReachableBeforeTheirSession);

		// The invoke is resumed.
		await trees.SuspendTree(sessionId);
		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => result.GetResult().AsTask());

		var resumed = await scopeManager.Start(new ResumedStateMachine(sessionId), SecurityContext.Standard);
		await Send(dispatcher, sessionId, name: @"next");
		await resumed.GetResult();

		Assert.AreEqual(expected: 2, startOrder.ReachableInvokes);
		Assert.AreEqual(expected: 0, startOrder.InvokesReachableBeforeTheirSession);
		Assert.AreEqual(expected: 1, labels.Count(@"fin"));
		Assert.AreEqual(expected: 0, labels.Count(@"failed"));

		await host.Stop();
	}

	private static ValueTask Send(IStateMachineDispatcher dispatcher, SessionId sessionId, string name) =>
		dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

	/// <summary>
	///     Sees both moments: the session of a machine becomes known, and an invoke becomes reachable. The session of an
	///     invoked machine has the value of the unique id of its invoke.
	/// </summary>
	private sealed class StartOrder : StateMachineCollection, IExternalServiceGlobalCollection
	{
		private readonly ExternalServiceGlobalCollection _invokes = new();

		private readonly HashSet<string> _knownSessions = [];

		public int ReachableInvokes { get; private set; }

		public int InvokesReachableBeforeTheirSession { get; private set; }

	#region Interface IExternalServiceGlobalCollection

		public void Register(UniqueInvokeId uniqueInvokeId) => _invokes.Register(uniqueInvokeId);

		public void SetExternalServiceController(UniqueInvokeId uniqueInvokeId, IExternalServiceController externalServiceController)
		{
			lock (_knownSessions)
			{
				ReachableInvokes++;

				if (!_knownSessions.Contains(uniqueInvokeId.Value))
				{
					InvokesReachableBeforeTheirSession++;
				}
			}

			_invokes.SetExternalServiceController(uniqueInvokeId, externalServiceController);
		}

		public void Unregister(UniqueInvokeId uniqueInvokeId) => _invokes.Unregister(uniqueInvokeId);

		public ValueTask<bool> TryDispatch(UniqueInvokeId uniqueInvokeId, IIncomingEvent incomingEvent, CancellationToken token) => _invokes.TryDispatch(uniqueInvokeId, incomingEvent, token);

	#endregion

		public override void Register(SessionId sessionId)
		{
			lock (_knownSessions)
			{
				_knownSessions.Add(sessionId.Value);
			}

			base.Register(sessionId);
		}

		public override void Unregister(SessionId sessionId)
		{
			lock (_knownSessions)
			{
				_knownSessions.Remove(sessionId.Value);
			}

			base.Unregister(sessionId);
		}
	}
}
