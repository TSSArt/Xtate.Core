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

using System.Buffers;
using Xtate.Ancestor.Extensions;
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter.Extensions;
using Xtate.Interpreter.Internal;
using Xtate.Interpreter.Model;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.StateMachine;
using Xtate.StateMachine.Internal;

namespace Xtate.Interpreter.Services;

using DefaultHistoryContent = Dictionary<IIdentifier, ImmutableArray<IExecEvaluator>>;

public class StateMachineInterpreter : IStateMachineInterpreter
{
	private const int PlatformErrorEventId = 11001;

	private const int ExecutionErrorEventId = 11002;

	private const int CommunicationErrorEventId = 11003;

	private const int InterpreterStateEventId = 11004;

	private const int EventProcessingEventId = 11005;

	private const int EnteringStateEventId = 11006;

	private const int EnteredStateEventId = 11007;

	private const int ExitingStateEventId = 11008;

	private const int ExitedStateEventId = 11009;

	private const int ExecutingTransitionEventId = 11010;

	private const int ExecutedTransitionEventId = 11011;

	private const int MachineDestroyedEventId = 11012;

	private const int LiveLockEventId = 11013;

	private const int UnhandledErrorEventId = 11014;

	private const int InternalEventsDroppedEventId = 11015;

	private const int InvokeEventDroppedEventId = 11016;

	private const int NoTransitionEventId = 11017;

	private const int UnreadEventsEventId = 11018;

	private readonly CancellationTokenSource _destroySource = new();

	private StateMachineDestroyedException? _stateMachineDestroyedException;

	public required StateMachineRuntimeError StateMachineRuntimeError { private get; [SetByIoC] init; }

	/// <summary>
	///     The state machine has not entered a top-level final state yet. An interpreter that goes on with a state machine
	///     from a stored state, where the final state may be entered already, sets it from that state.
	/// </summary>
	protected bool IsRunning { get; set; } = true;

	public required IStateMachineArguments StateMachineArguments { private get; [SetByIoC] init; }

	public required DataConverter DataConverter { private get; [SetByIoC] init; }

	public required ICaseSensitivity CaseSensitivity { private get; [SetByIoC] init; }

	public required IEventReader EventReader { private get; [SetByIoC] init; }

	public required ILogger<StateMachineInterpreter> Logger { private get; [SetByIoC] init; }

	public required IInterpreterModel Model { private get; [SetByIoC] init; }

	public required IReadOnlyCollection<INotifyStateChanged> NotifyStateChanged { private get; [SetByIoC] init; }

	public required IUnhandledErrorBehaviour? UnhandledErrorBehaviour { private get; [SetByIoC] init; }

	public required IStateMachineContext StateMachineContext { private get; [SetByIoC] init; }

	public required IInvokeController InvokeController { private get; [SetByIoC] init; }

	public required DisposeToken DisposeToken { private get; [SetByIoC] init; }

#region Interface IStateMachineInterpreter

	public virtual async ValueTask<DataModelValue> Run()
	{
		await Interpret().ConfigureAwait(false);

		await ProcessRemainingInternalQueue().ConfigureAwait(false);

		return StateMachineContext.DoneData;
	}

	public virtual void TriggerDestroySignal(Exception? reason = null) => Destroy(StateMachineRuntimeError.DestroySignalError(reason));

#endregion

	private void Destroy(StateMachineDestroyedException exception)
	{
		_stateMachineDestroyedException = exception;

		StopWaitingExternalEvents();

		_destroySource.Cancel();
	}

	protected void StopWaitingExternalEvents() => EventReader.Complete();

	private async ValueTask ProcessRemainingInternalQueue()
	{
		var internalQueue = StateMachineContext.InternalQueue;
		var droppedNames = new List<string>();

		while (internalQueue.Count > 0)
		{
			var internalEvent = internalQueue.Dequeue();

			droppedNames.Add($"{internalEvent.Name}");

			if (internalEvent.Name.IsError())
			{
				await ProcessUnhandledError(internalEvent).ConfigureAwait(false);

				ThrowIfDestroying();
			}
		}

		if (droppedNames.Count > 0)
		{
			await Logger.Write(
							Level.Debug, InternalEventsDroppedEventId,
							$@"Internal events left in the queue are dropped. Count: [{droppedNames.Count:@count}], Names: [{string.Join(separator: ",", droppedNames):@eventNames}]")
						.ConfigureAwait(false);
		}
	}

	protected virtual async ValueTask NotifyInterpreterState(StateMachineInterpreterState state)
	{
		await Logger.Write(Level.Trace, InterpreterStateEventId, $@"Interpreter state has changed to '{state}'").ConfigureAwait(false);

		foreach (var notifyStateChanged in NotifyStateChanged)
		{
			await notifyStateChanged.OnChanged(state).ConfigureAwait(false);
		}
	}

	protected virtual async ValueTask Interpret()
	{
		StateMachineContext.DestroyToken = _destroySource.Token;

		try
		{
			await EnterSteps().ConfigureAwait(false);
			await MainEventLoop().ConfigureAwait(false);

			ThrowIfDestroying();
		}
		catch (Exception ex) when (GetDestroyed(ex) is { } destroyed)
		{
			await LogDestroy(destroyed).ConfigureAwait(false);
			await NotifyInterpreterState(StateMachineInterpreterState.Destroying).ConfigureAwait(false);
			await ExitSteps().ConfigureAwait(false);

			// A script stopped by the destroy ends the machine with the destroy exception.
			if (IsDestroyCancellation(ex))
			{
				throw destroyed;
			}

			throw;
		}
		catch (Exception ex)
		{
			await HandleMainLoopException(ex).ConfigureAwait(false);

			throw;
		}

		await ExitSteps().ConfigureAwait(false);
	}

	// A live lock is recorded where it is detected, with the numbers behind the decision.
	private async ValueTask LogDestroy(StateMachineDestroyedException destroyed)
	{
		if (destroyed.Reason is not DestroyReason.LiveLock)
		{
			await Logger.Write(
							Level.Info, MachineDestroyedEventId, $@"State machine is destroyed. Reason: [{destroyed.Reason:@reason}], Cause: [{destroyed.InnerException?.GetType().Name:@causeType}]")
						.ConfigureAwait(false);
		}
	}

	protected virtual ValueTask HandleMainLoopException(Exception ex) => NotifyInterpreterState(StateMachineInterpreterState.Terminated);

	protected virtual async ValueTask EnterSteps()
	{
		await NotifyInterpreterState(StateMachineInterpreterState.Accepted).ConfigureAwait(false);
		await InitializeDataModels().ConfigureAwait(false);
		await ExecuteGlobalScript().ConfigureAwait(false);
		await NotifyInterpreterState(StateMachineInterpreterState.Started).ConfigureAwait(false);
		await InitialEnterStates().ConfigureAwait(false);
	}

	protected virtual async ValueTask ExitSteps()
	{
		// The exit handlers run to their end, also when the machine is being destroyed.
		StateMachineContext.DestroyToken = CancellationToken.None;

		await ExitInterpreter().ConfigureAwait(false);

		// The names are not known without reading the events, and the queue may be a persisted one.
		if (EventReader.Count is > 0 and var count)
		{
			await Logger.Write(Level.Debug, UnreadEventsEventId, $@"External events left in the queue are dropped. Count: [{count:@count}]").ConfigureAwait(false);
		}

		await NotifyInterpreterState(StateMachineInterpreterState.Completed).ConfigureAwait(false);
	}

	protected virtual async ValueTask InitializeDataModels()
	{
		if (Model.Root.DataModel is { } dataModel)
		{
			await InitializeDataModel(dataModel, StateMachineArguments.Arguments.AsListOrDefault()).ConfigureAwait(false);
		}

		if (Model.Root is { Binding: BindingType.Early } stateMachineNode)
		{
			foreach (var stateNode in stateMachineNode.States)
			{
				await InitializeDataModelRecursive(stateNode).ConfigureAwait(false);
			}
		}
	}

	private async ValueTask InitializeDataModelRecursive(StateEntityNode stateEntityNode)
	{
		if (stateEntityNode is ParallelNode or StateNode)
		{
			if (stateEntityNode.DataModel is { } dataModelNode)
			{
				await InitializeDataModel(dataModelNode).ConfigureAwait(false);
			}

			if (stateEntityNode.States is { IsDefaultOrEmpty: false } states)
			{
				foreach (var stateNode in states)
				{
					await InitializeDataModelRecursive(stateNode).ConfigureAwait(false);
				}
			}
		}
	}

	protected virtual ValueTask InitialEnterStates() => EnterStates([Model.Root.Initial.Transition]);

	protected virtual async ValueTask MainEventLoop()
	{
		while (await MainEventLoopIteration().ConfigureAwait(false)) { }
	}

	protected virtual async ValueTask<bool> MainEventLoopIteration()
	{
		if (!await Macrostep().ConfigureAwait(false))
		{
			return false;
		}

		if (await StartInvokeLoop().ConfigureAwait(false))
		{
			return true;
		}

		return await ExternalQueueProcess().ConfigureAwait(false);
	}

	protected virtual async ValueTask<bool> StartInvokeLoop()
	{
		foreach (var state in StateMachineContext.StatesToInvoke.ToSortedList(StateEntityNode.EntryOrder))
		{
			foreach (var invoke in state.Invoke)
			{
				var invokeId = InvokeId.New(state.Id, invoke.Id);

				await StartInvoke(invokeId, invoke).ConfigureAwait(false);
			}
		}

		StateMachineContext.StatesToInvoke.Clear();

		return !await IsInternalQueueEmpty().ConfigureAwait(false);
	}

	protected virtual async ValueTask<bool> ExternalQueueProcess()
	{
		if (await ExternalEventTransitions().ConfigureAwait(false) is { Count: > 0 } transitions)
		{
			return await Microstep(transitions).ConfigureAwait(false);
		}

		return IsRunning;
	}

	protected virtual async ValueTask<bool> Macrostep()
	{
		using var liveLockDetector = LiveLockDetector.Create();

		while (await MacrostepIteration().ConfigureAwait(false))
		{
			if (liveLockDetector.IsLiveLockDetected(StateMachineContext.InternalQueue.Count))
			{
				var activeStates = string.Join(separator: ",", StateMachineContext.Configuration.ToFilteredSortedList(s => s.IsAtomicState, StateEntityNode.EntryOrder).Select(s => s.Id));

				await Logger.Write(
								Level.Warning, LiveLockEventId,
								$@"Live lock detected, state machine is destroyed. ActiveStates: [{activeStates:@activeStates}], InternalQueueLength: [{StateMachineContext.InternalQueue.Count:@internalQueueLength}]")
							.ConfigureAwait(false);

				throw StateMachineRuntimeError.LiveLockError();
			}
		}

		return IsRunning;
	}

	protected virtual async ValueTask<bool> MacrostepIteration()
	{
		if (await SelectTransitions(incomingEvent: null).ConfigureAwait(false) is { Count: > 0 } transitions)
		{
			return await Microstep(transitions).ConfigureAwait(false);
		}

		return await InternalQueueProcess().ConfigureAwait(false);
	}

	protected virtual ValueTask<bool> IsInternalQueueEmpty() => new(StateMachineContext.InternalQueue.Count == 0);

	protected virtual async ValueTask<bool> InternalQueueProcess()
	{
		if (await IsInternalQueueEmpty().ConfigureAwait(false))
		{
			return false;
		}

		if (await SelectInternalEventTransitions().ConfigureAwait(false) is { Count: > 0 } transitions)
		{
			return await Microstep(transitions).ConfigureAwait(false);
		}

		return IsRunning;
	}

	protected virtual async ValueTask<List<TransitionNode>> SelectInternalEventTransitions()
	{
		var internalEvent = StateMachineContext.InternalQueue.Dequeue();

		var eventModel = DataConverter.FromEvent(internalEvent);
		StateMachineContext.DataModel.SetInternal(key: @"_event", CaseSensitivity.CaseInsensitive, eventModel, DataModelAccess.ReadOnly);

		await Logger.Write(Level.Trace, EventProcessingEventId, $@"Processing {internalEvent.Type:@eventType} event '{internalEvent.Name:@eventName}'", internalEvent).ConfigureAwait(false);

		var transitions = await SelectTransitions(internalEvent).ConfigureAwait(false);

		if (transitions.Count == 0)
		{
			if (internalEvent.Name.IsError())
			{
				await ProcessUnhandledError(internalEvent).ConfigureAwait(false);
			}
			else
			{
				await Logger.Write(Level.Debug, NoTransitionEventId, $@"No transition is enabled for {internalEvent.Type:@eventType} event '{internalEvent.Name:@eventName}', the event is discarded")
							.ConfigureAwait(false);
			}
		}

		return transitions;
	}

	private async ValueTask ProcessUnhandledError(IIncomingEvent incomingEvent)
	{
		var unhandledErrorBehaviour = UnhandledErrorBehaviour?.Behaviour ?? Interpreter.UnhandledErrorBehaviour.DestroyStateMachine;

		var logLevel = unhandledErrorBehaviour == Interpreter.UnhandledErrorBehaviour.IgnoreError ? Level.Warning : Level.Error;
		var exception = incomingEvent.UseAncestor.Is<Exception>(out var ancestor) ? ancestor : null;

		if (exception is null)
		{
			await Logger.Write(logLevel, UnhandledErrorEventId, $@"Error event '{incomingEvent.Name:@eventName}' is not handled by any transition. Behaviour: [{unhandledErrorBehaviour:@behaviour}]")
						.ConfigureAwait(false);
		}
		else
		{
			await Logger.Write(
							logLevel, UnhandledErrorEventId, $@"Error event '{incomingEvent.Name:@eventName}' is not handled by any transition. Behaviour: [{unhandledErrorBehaviour:@behaviour}]",
							exception)
						.ConfigureAwait(false);
		}

		switch (unhandledErrorBehaviour)
		{
			case Interpreter.UnhandledErrorBehaviour.DestroyStateMachine:
				Destroy(StateMachineRuntimeError.UnhandledError(GetUnhandledErrorException()));

				break;

			case Interpreter.UnhandledErrorBehaviour.TerminateStateMachine:
				throw GetUnhandledErrorException();

			case Interpreter.UnhandledErrorBehaviour.IgnoreError:
				break;

			default:
				throw Infra.Unmatched(unhandledErrorBehaviour);
		}

		return;

		StateMachineUnhandledErrorException GetUnhandledErrorException() => new(Resources.Exception_UnhandledException, exception);
	}

	protected virtual async ValueTask<List<TransitionNode>> SelectTransitions(IIncomingEvent? incomingEvent)
	{
		var transitions = new List<TransitionNode>();

		foreach (var state in StateMachineContext.Configuration.ToFilteredSortedList(s => s.IsAtomicState, StateEntityNode.EntryOrder))
		{
			await FindTransitionForState(transitions, state, incomingEvent).ConfigureAwait(false);
		}

		return RemoveConflictingTransitions(transitions);
	}

	protected virtual async ValueTask<List<TransitionNode>> ExternalEventTransitions()
	{
		var externalEvent = await ReadExternalEventFiltered().ConfigureAwait(false);

		var eventModel = DataConverter.FromEvent(externalEvent);
		StateMachineContext.DataModel.SetInternal(key: @"_event", CaseSensitivity.CaseInsensitive, eventModel, DataModelAccess.ReadOnly);

		await Logger.Write(Level.Trace, EventProcessingEventId, $@"Processing {externalEvent.Type:@eventType} event '{externalEvent.Name:@eventName}'", externalEvent).ConfigureAwait(false);

		foreach (var state in StateMachineContext.Configuration)
		{
			foreach (var invoke in state.Invoke)
			{
				if (invoke.CurrentInvokeId == externalEvent.InvokeId)
				{
					await ApplyFinalize(invoke).ConfigureAwait(false);
				}

				if (invoke.AutoForward)
				{
					await ForwardEvent(invoke, externalEvent).ConfigureAwait(false);
				}
			}
		}

		var transitions = await SelectTransitions(externalEvent).ConfigureAwait(false);

		if (transitions.Count == 0)
		{
			await Logger.Write(Level.Debug, NoTransitionEventId, $@"No transition is enabled for {externalEvent.Type:@eventType} event '{externalEvent.Name:@eventName}', the event is discarded")
						.ConfigureAwait(false);
		}

		return transitions;
	}

	private async ValueTask<IIncomingEvent> ReadExternalEventFiltered()
	{
		while (true)
		{
			var incomingEvent = await ReadExternalEvent().ConfigureAwait(false);

			if (incomingEvent.InvokeId is null || IsInvokeActive(incomingEvent.InvokeId))
			{
				return incomingEvent;
			}

			await Logger.Write(
							Level.Debug, InvokeEventDroppedEventId,
							$@"Event '{incomingEvent.Name:@eventName}' of an invoke that is not active is dropped. InvokeId: [{incomingEvent.InvokeId:@invokeId}], SendId: [{incomingEvent.SendId:@sendId}]")
						.ConfigureAwait(false);
		}
	}

	// An invoke started again keeps the id of the document, so the unique id tells its events from those of the cancelled one.
	private bool IsInvokeActive(InvokeId invokeId)
	{
		foreach (var invoke in StateMachineContext.ActiveInvokes)
		{
			if (invoke.CurrentInvokeId?.UniqueId == invokeId.UniqueId)
			{
				return true;
			}
		}

		return false;
	}

	protected virtual async ValueTask<IIncomingEvent> ReadExternalEvent()
	{
		ThrowIfDestroying();

		if (EventReader.TryReadEvent(out var incomingEvent))
		{
			return incomingEvent;
		}

		return await WaitForExternalEvent().ConfigureAwait(false);
	}

	protected virtual async ValueTask<IIncomingEvent> WaitForExternalEvent()
	{
		await NotifyInterpreterState(StateMachineInterpreterState.Waiting).ConfigureAwait(false);

		while (await EventReader.WaitToEvent().ConfigureAwait(false))
		{
			if (EventReader.TryReadEvent(out var incomingEvent))
			{
				await NotifyInterpreterState(StateMachineInterpreterState.Proceed).ConfigureAwait(false);

				return incomingEvent;
			}
		}

		await NotifyInterpreterState(StateMachineInterpreterState.Proceed).ConfigureAwait(false);

		await ExternalQueueCompleted().ConfigureAwait(false);

		// The scope of the machine is disposed, and the queue with it: the machine is cancelled, it did not fail.
		DisposeToken.ThrowIfCancellationRequested();

		throw StateMachineRuntimeError.QueueClosedError();
	}

	protected virtual ValueTask ExternalQueueCompleted()
	{
		ThrowIfDestroying();

		return default;
	}

	protected void ThrowIfDestroying()
	{
		if (_stateMachineDestroyedException is { } exception)
		{
			throw exception;
		}
	}

	protected virtual async ValueTask ExitInterpreter()
	{
		var statesToExit = StateMachineContext.Configuration.ToSortedList(StateEntityNode.ExitOrder);

		foreach (var state in statesToExit)
		{
			foreach (var onExit in state.OnExit)
			{
				await RunExecutableEntity(onExit.ActionEvaluators).ConfigureAwait(false);
			}

			foreach (var invoke in state.Invoke)
			{
				await CancelInvoke(invoke).ConfigureAwait(false);
			}

			StateMachineContext.Configuration.Delete(state);

			if (state is FinalNode { Parent: StateMachineNode } final)
			{
				await EvaluateDoneData(final).ConfigureAwait(false);
			}
		}
	}

	private async ValueTask FindTransitionForState(List<TransitionNode> transitionNodes, StateEntityNode state, IIncomingEvent? incomingEvent)
	{
		foreach (var transition in state.Transitions)
		{
			if (EventMatch(transition.EventDescriptors, incomingEvent) && await ConditionMatch(transition).ConfigureAwait(false))
			{
				if (!transitionNodes.Contains(transition))
				{
					transitionNodes.Add(transition);
				}

				return;
			}
		}

		if (state.Parent is not StateMachineNode)
		{
			await FindTransitionForState(transitionNodes, state.Parent!, incomingEvent).ConfigureAwait(false);
		}
	}

	private static bool EventMatch(EventDescriptors eventDescriptors, IIncomingEvent? incomingEvent)
	{
		if (incomingEvent is null)
		{
			return eventDescriptors.IsDefault;
		}

		if (eventDescriptors.IsDefault)
		{
			return false;
		}

		foreach (var eventDescriptor in eventDescriptors)
		{
			if (incomingEvent.Name.IsMatchedToEventDescriptor(eventDescriptor.Value))
			{
				return true;
			}
		}

		return false;
	}

	private async ValueTask<bool> ConditionMatch(TransitionNode transition)
	{
		var condition = transition.ConditionEvaluator;

		if (condition is null)
		{
			return true;
		}

		try
		{
			return await condition.EvaluateBoolean().ConfigureAwait(false);
		}
		catch (Exception ex) when (IsError(ex))
		{
			await Error(transition, ex).ConfigureAwait(false);

			return false;
		}
	}

	private List<TransitionNode> RemoveConflictingTransitions(List<TransitionNode> enabledTransitions)
	{
		var filteredTransitions = new List<TransitionNode>();
		List<TransitionNode>? transitionsToRemove = null;
		List<TransitionNode>? tr1 = null;
		List<TransitionNode>? tr2 = null;

		foreach (var t1 in enabledTransitions)
		{
			var t1Preempted = false;
			transitionsToRemove?.Clear();

			foreach (var t2 in filteredTransitions)
			{
				(tr1 ??= [null!])[0] = t1;
				(tr2 ??= [null!])[0] = t2;

				if (HasIntersection(ComputeExitSet(tr1), ComputeExitSet(tr2)))
				{
					if (IsDescendant(t1.Source, t2.Source))
					{
						(transitionsToRemove ??= []).Add(t2);
					}
					else
					{
						t1Preempted = true;

						break;
					}
				}
			}

			if (!t1Preempted)
			{
				if (transitionsToRemove is not null)
				{
					foreach (var t3 in transitionsToRemove)
					{
						filteredTransitions.Remove(t3);
					}
				}

				filteredTransitions.Add(t1);
			}
		}

		return filteredTransitions;
	}

	protected virtual async ValueTask<bool> Microstep(List<TransitionNode> enabledTransitions)
	{
		await ExitStates(enabledTransitions).ConfigureAwait(false);
		await ExecuteTransitionContent(enabledTransitions).ConfigureAwait(false);
		await EnterStates(enabledTransitions).ConfigureAwait(false);

		return IsRunning;
	}

	protected virtual async ValueTask ExitStates(List<TransitionNode> enabledTransitions)
	{
		foreach (var state in await PrepareStatesToExit(enabledTransitions).ConfigureAwait(false))
		{
			await Logger.Write(Level.Trace, ExitingStateEventId, $@"Exiting state [{state.Id:@stateId}]", state).ConfigureAwait(false);

			foreach (var onExit in state.OnExit)
			{
				await RunExecutableEntity(onExit.ActionEvaluators).ConfigureAwait(false);
			}

			foreach (var invoke in state.Invoke)
			{
				await CancelInvoke(invoke).ConfigureAwait(false);
			}

			StateMachineContext.Configuration.Delete(state);

			await Logger.Write(Level.Trace, ExitedStateEventId, $@"Exited state [{state.Id:@stateId}]", state).ConfigureAwait(false);
		}
	}

	/// <summary>
	///     Computes the states the transitions exit, in exit order, from the configuration before any of them is exited:
	///     they are no longer to be invoked, and the history of each is recorded.
	/// </summary>
	protected virtual ValueTask<List<StateEntityNode>> PrepareStatesToExit(List<TransitionNode> enabledTransitions)
	{
		var statesToExit = ComputeExitSet(enabledTransitions);

		foreach (var state in statesToExit)
		{
			StateMachineContext.StatesToInvoke.Delete(state);
		}

		var states = ToSortedList(statesToExit, StateEntityNode.ExitOrder);

		foreach (var state in states)
		{
			foreach (var history in state.HistoryStates)
			{
				var list = history.Type == HistoryType.Deep
					? StateMachineContext.Configuration.ToFilteredList(Deep, state)
					: StateMachineContext.Configuration.ToFilteredList(Shallow, state);

				StateMachineContext.HistoryValue.Set(history, list);

				continue;

				static bool Shallow(StateEntityNode node, StateEntityNode state) => node.Parent == state;

				static bool Deep(StateEntityNode node, StateEntityNode state) => node.IsAtomicState && IsDescendant(node, state);
			}
		}

		return new ValueTask<List<StateEntityNode>>(states);
	}

	private static void AddIfNotExists<T>(List<T> list, T item)
	{
		if (!list.Contains(item))
		{
			list.Add(item);
		}
	}

	private static List<StateEntityNode> ToSortedList(List<StateEntityNode> list, IComparer<StateEntityNode> comparer)
	{
		var result = new List<StateEntityNode>(list);
		result.Sort(comparer);

		return result;
	}

	private static bool HasIntersection(List<StateEntityNode> list1, List<StateEntityNode> list2)
	{
		foreach (var item in list1)
		{
			if (list2.Contains(item))
			{
				return true;
			}
		}

		return false;
	}

	protected virtual async ValueTask EnterStates(List<TransitionNode> enabledTransitions)
	{
		var statesToEnter = new List<StateEntityNode>();
		var statesForDefaultEntry = new List<CompoundNode>();
		var defaultHistoryContent = new DefaultHistoryContent();

		ComputeEntrySet(enabledTransitions, statesToEnter, statesForDefaultEntry, defaultHistoryContent);

		foreach (var state in ToSortedList(statesToEnter, StateEntityNode.EntryOrder))
		{
			await Logger.Write(Level.Trace, EnteringStateEventId, $@"Entering state [{state.Id:@stateId}]", state).ConfigureAwait(false);

			StateMachineContext.Configuration.AddIfNotExists(state);
			StateMachineContext.StatesToInvoke.AddIfNotExists(state);

			if (Model.Root.Binding == BindingType.Late && state.DataModel is { } dataModel)
			{
				await InitializeDataModel(dataModel).ConfigureAwait(false);
			}

			foreach (var onEntry in state.OnEntry)
			{
				await RunExecutableEntity(onEntry.ActionEvaluators).ConfigureAwait(false);
			}

			if (state is CompoundNode compound && statesForDefaultEntry.Contains(compound))
			{
				await RunExecutableEntity(compound.Initial.Transition.ActionEvaluators).ConfigureAwait(false);
			}

			if (defaultHistoryContent.TryGetValue(state.Id, out var action))
			{
				await RunExecutableEntity(action).ConfigureAwait(false);
			}

			if (state is FinalNode final)
			{
				await EnterFinalState(final).ConfigureAwait(false);
			}

			await Logger.Write(Level.Trace, EnteredStateEventId, $@"Entered state [{state.Id:@stateId}]", state).ConfigureAwait(false);
		}
	}

	/// <summary>
	///     A final state that was entered ends the state machine, or completes its parent: the done events go into the
	///     internal queue.
	/// </summary>
	protected virtual async ValueTask EnterFinalState(FinalNode final)
	{
		if (final.Parent is StateMachineNode)
		{
			IsRunning = false;

			return;
		}

		var parent = final.Parent;
		var grandparent = parent!.Parent;

		DataModelValue doneData = default;

		if (final.DoneData is not null)
		{
			doneData = await EvaluateDoneData(final.DoneData).ConfigureAwait(false);
		}

		StateMachineContext.InternalQueue.Enqueue(new IncomingEvent { Type = EventType.Internal, Name = EventName.GetDoneStateName(parent.Id), Data = doneData });

		// A completed parallel may in turn complete the parallel that encloses it.
		while (grandparent is ParallelNode && grandparent.States.All(IsInFinalState))
		{
			StateMachineContext.InternalQueue.Enqueue(new IncomingEvent { Type = EventType.Internal, Name = EventName.GetDoneStateName(grandparent.Id) });

			grandparent = grandparent.Parent;
		}
	}

	private async ValueTask<DataModelValue> EvaluateDoneData(DoneDataNode doneData)
	{
		try
		{
			return await doneData.Evaluate().ConfigureAwait(false);
		}
		catch (Exception ex) when (IsError(ex))
		{
			await Error(doneData, ex).ConfigureAwait(false);
		}

		return default;
	}

	private bool IsInFinalState(StateEntityNode state)
	{
		if (state is CompoundNode)
		{
			return state.States.Any(Predicate, StateMachineContext.Configuration);

			static bool Predicate(StateEntityNode s, OrderedSet<StateEntityNode> cfg) => s is FinalNode && cfg.IsMember(s);
		}

		if (state is ParallelNode)
		{
			return state.States.All(IsInFinalState);
		}

		return false;
	}

	private void ComputeEntrySet(List<TransitionNode> transitions,
								 List<StateEntityNode> statesToEnter,
								 List<CompoundNode> statesForDefaultEntry,
								 DefaultHistoryContent defaultHistoryContent)
	{
		foreach (var transition in transitions)
		{
			foreach (var state in transition.TargetState)
			{
				AddDescendantStatesToEnter(state, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
			}

			var ancestor = GetTransitionDomain(transition);

			foreach (var state in GetEffectiveTargetStates(transition))
			{
				AddAncestorStatesToEnter(state, ancestor, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
			}
		}
	}

	private List<StateEntityNode> ComputeExitSet(List<TransitionNode> transitions)
	{
		var statesToExit = new List<StateEntityNode>();

		foreach (var transition in transitions)
		{
			if (!transition.Target.IsDefault)
			{
				var domain = GetTransitionDomain(transition);

				foreach (var state in StateMachineContext.Configuration)
				{
					if (IsDescendant(state, domain))
					{
						AddIfNotExists(statesToExit, state);
					}
				}
			}
		}

		return statesToExit;
	}

	private void AddDescendantStatesToEnter(StateEntityNode state,
											List<StateEntityNode> statesToEnter,
											List<CompoundNode> statesForDefaultEntry,
											DefaultHistoryContent defaultHistoryContent)
	{
		if (state is HistoryNode history)
		{
			if (StateMachineContext.HistoryValue.TryGetValue(history, out var states))
			{
				foreach (var s in states)
				{
					AddDescendantStatesToEnter(s, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
				}

				foreach (var s in states)
				{
					AddAncestorStatesToEnter(s, state.Parent, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
				}
			}
			else
			{
				defaultHistoryContent[state.Parent!.Id] = history.Transition.ActionEvaluators;

				foreach (var s in history.Transition.TargetState)
				{
					AddDescendantStatesToEnter(s, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
				}

				foreach (var s in history.Transition.TargetState)
				{
					AddAncestorStatesToEnter(s, state.Parent, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
				}
			}
		}
		else
		{
			AddIfNotExists(statesToEnter, state);

			if (state is CompoundNode compound)
			{
				AddIfNotExists(statesForDefaultEntry, compound);

				foreach (var s in compound.Initial.Transition.TargetState)
				{
					AddDescendantStatesToEnter(s, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
				}

				foreach (var s in compound.Initial.Transition.TargetState)
				{
					AddAncestorStatesToEnter(s, state, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
				}
			}
			else
			{
				if (state is ParallelNode)
				{
					foreach (var child in state.States)
					{
						if (!statesToEnter.Exists(IsDescendant, child))
						{
							AddDescendantStatesToEnter(child, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
						}
					}
				}
			}
		}
	}

	private void AddAncestorStatesToEnter(StateEntityNode state,
										  StateEntityNode? ancestor,
										  List<StateEntityNode> statesToEnter,
										  List<CompoundNode> statesForDefaultEntry,
										  DefaultHistoryContent defaultHistoryContent)
	{
		var ancestors = GetProperAncestors(state, ancestor);

		if (ancestors is null)
		{
			return;
		}

		foreach (var anc in ancestors)
		{
			AddIfNotExists(statesToEnter, anc);

			if (anc is ParallelNode)
			{
				foreach (var child in anc.States)
				{
					if (!statesToEnter.Exists(IsDescendant, child))
					{
						AddDescendantStatesToEnter(child, statesToEnter, statesForDefaultEntry, defaultHistoryContent);
					}
				}
			}
		}
	}

	private static bool IsDescendant(StateEntityNode state1, StateEntityNode? state2)
	{
		for (var s = state1.Parent; s is not null; s = s.Parent)
		{
			if (s == state2)
			{
				return true;
			}
		}

		return false;
	}

	private StateEntityNode? GetTransitionDomain(TransitionNode transition)
	{
		var tstates = GetEffectiveTargetStates(transition);

		if (tstates.Count == 0)
		{
			return null;
		}

		if (transition.Type == TransitionType.Internal && transition.Source is CompoundNode && tstates.TrueForAll(IsDescendant, transition.Source))
		{
			return transition.Source;
		}

		return FindLcca(transition.Source, tstates);
	}

	private static StateEntityNode? FindLcca(StateEntityNode headState, List<StateEntityNode> tailStates)
	{
		var ancestors = GetProperAncestors(headState, state2: null);

		if (ancestors is null)
		{
			return null;
		}

		foreach (var anc in ancestors)
		{
			if (tailStates.TrueForAll(IsDescendant, anc))
			{
				return anc;
			}
		}

		return null;
	}

	private static List<StateEntityNode>? GetProperAncestors(StateEntityNode state1, StateEntityNode? state2)
	{
		List<StateEntityNode>? states = null;

		for (var s = state1.Parent; s is not null; s = s.Parent)
		{
			if (s == state2)
			{
				return states;
			}

			(states ??= []).Add(s);
		}

		return state2 is null ? states : null;
	}

	private List<StateEntityNode> GetEffectiveTargetStates(TransitionNode transition)
	{
		var targets = new List<StateEntityNode>();

		foreach (var state in transition.TargetState)
		{
			if (state is HistoryNode history)
			{
				if (!StateMachineContext.HistoryValue.TryGetValue(history, out var values))
				{
					values = GetEffectiveTargetStates(history.Transition);
				}

				foreach (var s in values)
				{
					AddIfNotExists(targets, s);
				}
			}
			else
			{
				AddIfNotExists(targets, state);
			}
		}

		return targets;
	}

	protected virtual async ValueTask ExecuteTransitionContent(List<TransitionNode> transitions)
	{
		foreach (var transition in transitions)
		{
			var traceEnabled = Logger.IsEnabled(Level.Trace);

			if (traceEnabled)
			{
				if (transition.EventDescriptors.IsDefault)
				{
					await Logger.Write(Level.Trace, ExecutingTransitionEventId, $@"Executing eventless {transition.Type:@type} transition to '{transition.Target:@target}'", transition)
								.ConfigureAwait(false);
				}
				else
				{
					await Logger.Write(
									Level.Trace, ExecutingTransitionEventId,
									$@"Executing {transition.Type:@type} transition to '{transition.Target:@target}'. Event descriptor '{transition.EventDescriptors:@event}'", transition)
								.ConfigureAwait(false);
				}
			}

			await RunExecutableEntity(transition.ActionEvaluators).ConfigureAwait(false);

			if (traceEnabled)
			{
				if (transition.EventDescriptors.IsDefault)
				{
					await Logger.Write(Level.Trace, ExecutedTransitionEventId, $@"Executed eventless {transition.Type:@type} transition to '{transition.Target:@target}'", transition)
								.ConfigureAwait(false);
				}
				else
				{
					await Logger.Write(
									Level.Trace, ExecutedTransitionEventId,
									$@"Executed {transition.Type:@type} transition to '{transition.Target:@target}'. Event descriptor '{transition.EventDescriptors:@event}'", transition)
								.ConfigureAwait(false);
				}
			}
		}
	}

	protected virtual async ValueTask RunExecutableEntity(ImmutableArray<IExecEvaluator> action)
	{
		if (!action.IsDefaultOrEmpty)
		{
			foreach (var executableEntity in action)
			{
				try
				{
					await executableEntity.Execute().ConfigureAwait(false);
				}
				catch (Exception ex) when (IsError(ex))
				{
					await Error(executableEntity, ex).ConfigureAwait(false);

					break;
				}
			}
		}
	}

	// A script stopped by the destroy of the machine is not an error of the machine: the destroy goes on.
	protected virtual bool IsError(Exception ex) => ex is not OperationCanceledException || !(DisposeToken.IsCancellationRequested || IsDestroyCancellation(ex));

	private StateMachineDestroyedException? GetDestroyed(Exception ex) => IsDestroyCancellation(ex) ? _stateMachineDestroyedException : StateMachineRuntimeError.GetDestroyError(ex);

	// Only the cancellation the destroy itself caused: another operation may be cancelled at the same time for its own reason.
	private bool IsDestroyCancellation(Exception ex) => ex is OperationCanceledException canceled && canceled.CancellationToken == _destroySource.Token;

	private async ValueTask Error(object source, Exception exception)
	{
		SendId? sendId = null;

		var errorType = StateMachineRuntimeError.IsPlatformError(exception)
			? ErrorType.Platform
			: StateMachineRuntimeError.IsCommunicationError(exception, out sendId)
				? ErrorType.Communication
				: ErrorType.Execution;

		var name = errorType switch
				   {
					   ErrorType.Execution     => EventName.ErrorExecution,
					   ErrorType.Communication => EventName.ErrorCommunication,
					   ErrorType.Platform      => EventName.ErrorPlatform,
					   _                       => throw Infra.Unmatched(errorType)
				   };

		var incomingEvent = new IncomingEvent
							{
								Type = EventType.Platform,
								Name = name,
								Data = DataConverter.FromException(exception),
								SendId = sendId,
								Ancestor = exception
							};

		StateMachineContext.InternalQueue.Enqueue(incomingEvent);

		var entityId = source.UseAncestor.Is(out IDebugEntityId? id) ? id.EntityId : null;

		var eventId = errorType switch
					  {
						  ErrorType.Platform      => PlatformErrorEventId,
						  ErrorType.Execution     => ExecutionErrorEventId,
						  ErrorType.Communication => CommunicationErrorEventId,
						  _                       => throw Infra.Unmatched(errorType)
					  };

		await Logger.Write(Level.Error, eventId, $@"{errorType} error in entity [{entityId}].", exception).ConfigureAwait(false);
	}

	protected virtual async ValueTask ExecuteGlobalScript()
	{
		if (Model.Root.ScriptEvaluator is { } scriptEvaluator)
		{
			try
			{
				await scriptEvaluator.Execute().ConfigureAwait(false);
			}
			catch (Exception ex) when (IsError(ex))
			{
				await Error(scriptEvaluator, ex).ConfigureAwait(false);
			}
		}
	}

	private async ValueTask EvaluateDoneData(FinalNode final)
	{
		if (final.DoneData is not null)
		{
			StateMachineContext.DoneData = await EvaluateDoneData(final.DoneData).ConfigureAwait(false);
		}
	}

	private async ValueTask ForwardEvent(InvokeNode invoke, IIncomingEvent incomingEvent)
	{
		try
		{
			var invokeId = invoke.CurrentInvokeId;

			Infra.NotNull(invokeId);

			await InvokeController.Forward(invokeId, incomingEvent).ConfigureAwait(false);
		}
		catch (Exception ex) when (IsError(ex))
		{
			await Error(invoke, ex).ConfigureAwait(false);
		}
	}

	private ValueTask ApplyFinalize(InvokeNode invoke) => invoke.Finalize is not null ? RunExecutableEntity(invoke.Finalize.ActionEvaluators) : default;

	protected virtual async ValueTask StartInvoke(InvokeId invokeId, InvokeNode invoke)
	{
		try
		{
			Infra.Assert(invoke.CurrentInvokeId is null);

			var invokeData = await invoke.CreateInvokeData(invokeId).ConfigureAwait(false);

			invoke.CurrentInvokeId = invokeId;

			StateMachineContext.ActiveInvokes.Add(invoke);

			await InvokeController.Start(invokeData).ConfigureAwait(false);
		}
		catch (Exception ex) when (IsError(ex))
		{
			await Error(invoke, ex).ConfigureAwait(false);
		}
	}

	protected virtual async ValueTask CancelInvoke(InvokeNode invoke)
	{
		// A state left in the macrostep that entered it never started its invoke (W3C SCXML, 6.4): nothing to cancel.
		if (invoke.CurrentInvokeId is not { } invokeId)
		{
			return;
		}

		try
		{
			StateMachineContext.ActiveInvokes.Delete(invoke);

			invoke.CurrentInvokeId = null;

			await InvokeController.Cancel(invokeId, _stateMachineDestroyedException?.InnerException).ConfigureAwait(false);
		}
		catch (Exception ex) when (IsError(ex))
		{
			await Error(invoke, ex).ConfigureAwait(false);
		}
	}

	protected virtual async ValueTask InitializeDataModel(DataModelNode dataModel, DataModelList? defaultValues = null)
	{
		foreach (var node in dataModel.Data)
		{
			await InitializeData(node, defaultValues).ConfigureAwait(false);
		}
	}

	protected virtual async ValueTask InitializeData(DataNode data, DataModelList? defaultValues)
	{
		Infra.Requires(data);

		var id = data.Id;
		Infra.NotNull(id);

		if (defaultValues?[id, CaseSensitivity.CaseInsensitive] is not { Type: not DataModelValueType.Undefined } value)
		{
			try
			{
				value = await GetValue(data).ConfigureAwait(false);
			}
			catch (Exception ex) when (IsError(ex))
			{
				await Error(data, ex).ConfigureAwait(false);

				return;
			}
		}

		StateMachineContext.DataModel[id] = value;
	}

	private static async ValueTask<DataModelValue> GetValue(DataNode data)
	{
		if (data.SourceEvaluator is { } resourceEvaluator)
		{
			var obj = await resourceEvaluator.EvaluateObject().ConfigureAwait(false);

			return DataModelValue.FromObject(obj);
		}

		if (data.ExpressionEvaluator is { } expressionEvaluator)
		{
			var obj = await expressionEvaluator.EvaluateObject().ConfigureAwait(false);

			return DataModelValue.FromObject(obj);
		}

		if (data.InlineContentEvaluator is { } inlineContentEvaluator)
		{
			var obj = await inlineContentEvaluator.EvaluateObject().ConfigureAwait(false);

			return DataModelValue.FromObject(obj);
		}

		return default;
	}

	private struct LiveLockDetector : IDisposable
	{
		private const int IterationCount = 36;

		private int[]? _data;

		private int _index;

		private int _queueLength;

		private int _sum;

	#region Interface IDisposable

		public void Dispose()
		{
			if (_data is { } data)
			{
				_data = null;

				ArrayPool<int>.Shared.Return(data, clearArray: true);
			}
		}

	#endregion

		public static LiveLockDetector Create() => new() { _index = -1 };

		public bool IsLiveLockDetected(int queueLength)
		{
			if (_index == -1)
			{
				_queueLength = queueLength;
				_index = _sum = 0;

				return false;
			}

			_data ??= ArrayPool<int>.Shared.Rent(IterationCount);

			if (_index >= IterationCount)
			{
				if (_sum >= 0)
				{
					return true;
				}

				_sum -= _data[_index % IterationCount];
			}

			var delta = queueLength - _queueLength;
			_queueLength = queueLength;
			_sum += delta;
			_data[_index++ % IterationCount] = delta;

			return false;
		}
	}
}
