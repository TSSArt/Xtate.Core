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

using System.Threading;
using Xtate.DataModel;
using Xtate.Logging;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     What <see cref="OnDemandStateMachineDispatcher" /> does with an event for a state machine that is not in
///     memory.
/// </summary>
[TestClass]
public class OnDemandStateMachineDispatcherTest
{
	[TestMethod]
	public async Task EventForSessionInNoKnownTree_GoesToDeadLettersAndIsNotDispatchedAfterResume()
	{
		var sessionId = SessionId.FromString("unknown-machine");
		var incomingEvent = Mock.Of<IIncomingEvent>();
		var deadLetters = new Mock<IDeadLetterQueue<IStateMachineDispatcher>>();
		var scopeManager = new Mock<IOnDemandStateMachineScopeManager>();
		scopeManager.Setup(manager => manager.ResumeTree(sessionId)).ReturnsAsync(false);

		var dispatcher = new OnDemandStateMachineDispatcher
						 {
							 LoggerBase = Mock.Of<ILogger<StateMachineDispatcher>>(),
							 StateMachineCollection = new StateMachineCollection(),
							 DeadLetterQueue = deadLetters.Object,
							 ScopeManager = scopeManager.Object,
							 StateMachineDirectory = Mock.Of<IStateMachineDirectory>(),
							 StateMachineTreeCollection = new StateMachineTreeCollection { StateMachineTreeFactory = _ => throw new NotSupportedException() },
							 Logger = Mock.Of<ILogger<OnDemandStateMachineDispatcher>>()
						 };

		await dispatcher.Dispatch(sessionId, incomingEvent, CancellationToken.None);

		deadLetters.Verify(queue => queue.Enqueue(sessionId, incomingEvent), Times.Once);
		scopeManager.Verify(manager => manager.ResumeTree(sessionId), Times.Once);
		scopeManager.VerifyNoOtherCalls();
	}
}
