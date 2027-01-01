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
using Xtate.Class;
using Xtate.DataModel;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A host with persistence over a storage of the test. It records the labels of the log actions and the states of
///     the interpreters, so that a test waits for what the state machine does and compares it with a literal.
/// </summary>
internal sealed class PersistedTestHost : IAsyncDisposable
{
	private readonly Container _container;

	public PersistedTestHost(IStorageProvider storageProvider, PersistenceLevel level = PersistenceLevel.StableState, Action<IServiceCollection>? configure = null) =>
		_container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																					  {
																						  services.AddConstant(storageProvider);
																						  services.AddConstant(Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == level));
																						  services.AddConstant<ILogController>(Labels);
																						  services.AddConstant(States);
																						  services.AddImplementation<StateWitness>().For<INotifyStateChanged>();
																						  configure?.Invoke(services);
																					  });

	/// <summary>The labels of the log actions the state machines of this host executed.</summary>
	public Labels Labels { get; } = new();

	/// <summary>The states the interpreters of this host went through.</summary>
	public InterpreterStates States { get; } = new();

#region Interface IAsyncDisposable

	public ValueTask DisposeAsync() => _container.DisposeAsync();

#endregion

	public async Task<StateMachineResult> Start(string scxml, SessionId sessionId)
	{
		var scopeManager = await _container.GetRequiredService<IStateMachineScopeManager>();

		return await scopeManager.Start(new ScxmlStringStateMachine(scxml) { SessionId = sessionId }, SecurityContext.Standard);
	}

	public async Task<StateMachineResult> Start(StateMachineClass stateMachineClass)
	{
		var scopeManager = await _container.GetRequiredService<IStateMachineScopeManager>();

		return await scopeManager.Start(stateMachineClass, SecurityContext.Standard);
	}

	/// <summary>Starts the host: it resumes the state machines the storage keeps.</summary>
	public async Task Resume()
	{
		var host = await _container.GetRequiredService<IStateMachineHost>();

		await host.Start();
	}

	public async Task Send(SessionId sessionId, string name)
	{
		var dispatcher = await _container.GetRequiredService<IStateMachineDispatcher>();

		await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);
	}

	/// <summary>Suspends every state machine of the host, as a planned stop does.</summary>
	public async Task Suspend(StateMachineResult result)
	{
		var suspendControl = await _container.GetRequiredService<IHostSuspendControl>();
		suspendControl.Suspend();

		await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(async () => await result.GetResult());
	}

	public ValueTask<T> GetService<T>() where T : notnull => _container.GetRequiredService<T>();

	/// <summary>The states of the interpreters, in the order they were notified.</summary>
	internal sealed class InterpreterStates
	{
		private readonly Signal _changed = new();

		private readonly List<string> _states = [];

		private TaskCompletionSource? _gate;

		private string? _held;

		public async ValueTask Add(StateMachineInterpreterState state)
		{
			Task? wait;

			lock (_states)
			{
				_states.Add(state.ToString());

				wait = state.ToString() == _held ? _gate?.Task : null;
			}

			_changed.Raise();

			if (wait is not null)
			{
				await wait;
			}
		}

		/// <summary>An interpreter that notifies this state stays in the notification until <see cref="Release" />.</summary>
		public void Hold(string state)
		{
			lock (_states)
			{
				_held = state;
				_gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			}
		}

		public void Release()
		{
			lock (_states)
			{
				_held = null;
				_gate?.TrySetResult();
				_gate = null;
			}
		}

		public int Count(string state)
		{
			lock (_states)
			{
				return _states.Count(item => item == state);
			}
		}

		public override string ToString()
		{
			lock (_states)
			{
				return string.Join(separator: ", ", _states);
			}
		}

		/// <summary>
		///     Waits until the given number of state machines wait for an event now. An event that arrives while a state machine
		///     is busy is read without waiting, so the number of notifications of waiting does not tell it.
		/// </summary>
		public Task WaitForWaiting(int machines) => _changed.WaitFor(() => Count("Waiting") - Count("Proceed") >= machines, () => $"{machines} waiting. States: {this}");

		public Task WaitFor(string state, int count) => _changed.WaitFor(() => Count(state) >= count, () => $"{state} #{count}. States: {this}");

		/// <summary>
		///     Waits until the state machine has nothing to do: it waits for an event the given number of times, or it has
		///     completed. Says which of the two it is.
		/// </summary>
		public async Task<string> WaitForWaitingOrCompleted(int waiting)
		{
			await _changed.WaitFor(() => Count("Waiting") >= waiting || Count("Completed") >= 1, () => $"Waiting #{waiting} or Completed. States: {this}");

			return Count("Completed") >= 1 ? "Completed" : "Waiting";
		}
	}

	[InstantiatedByIoC]
	internal sealed class StateWitness : INotifyStateChanged
	{
		public required InterpreterStates States { private get; [SetByIoC] init; }

	#region Interface INotifyStateChanged

		public ValueTask OnChanged(StateMachineInterpreterState state) => States.Add(state);

	#endregion
	}
}
