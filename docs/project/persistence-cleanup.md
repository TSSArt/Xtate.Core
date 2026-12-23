# Persistence cleanup of Xtate.Core

Working notes for the cleanup of `src/Xtate.Core/src/Xtate.Core/Persistence` (basic and on-demand persisting). These notes
came from a review on 2026-12-20. Paths are relative to that folder unless they start with `src/`.

## Current state (2026-12-22)

- The defects found in the review are fixed, on top of `e503a337`. No test
  of Xtate.Core carries `[Ignore]` any more: the former repro tests (`*DefectTest`) run and pass, the two cycle tests in
  `StateMachinePersistedContextCycleDefectTest` among them.
- No cleanup item below is done. What was done once was undone with the first attempt, and the fixes did not bring it back.
- Guard tests for the cleanups exist and pass. They pin the behaviour a cleanup must keep.
- The fixes already shift the stored numbers of `Key`: they remove members (`Append`, `Insert`, `Operation`, `Remove`, the
  `Set…` group) and add `Count`, `Head` and `Tail`. Storage written by an earlier build is misread anyway, so another
  change of the stored numbers (24) costs least together with them.
- `./verify.ps1 -All` passes: 231 tests of Xtx and 10,566 other tests, 0 failed and 0 skipped.

## Cleanup items

The numbers are those of the review. "Done once" means the item was implemented, verified and then undone with the rest.

| # | Item | Notes |
| --- | --- | --- |
| 21 | `PersistedExternalServiceScopeManager` hand-rolls a record log (`Operation`, `Add`/`Remove`/`SetState` keys, `_record`, three rollback blocks, its own shrink). Move it onto `RecordLog`, as the four other journals are. | Done once. A design review confirmed the same stored layout, rollback on a failed write, compaction and numbering. |
| 22 | Persistence levels: the 24 `Enter`/`Exit` overrides, `StateBagKey` and `MethodState` (~500 lines) would reduce to one "entered" flag, and `PersistenceLevel` to on/off. | **The user rejected removing the level types.** Keep the levels. |
| 23 | Checkpoint levels in the storage: `StreamStorageWithRollback` is used only in a dev test, and production opens with `int.MaxValue`. `CheckPoint(int level)` → `CheckPoint()`, and `Shrink` loses its tail copy. | Tied to 22: the replay at the finer persistence levels relies on levels that a reopen can roll back. Do not do it without the user's agreement. |
| 24 | Dead code, used only by tests: `PersistedRouterEvent`; `DefaultTransactionalStorage` and its `For<ITransactionalStorage, string>` registration with the null-partition paths; `IStorageProvider.RemoveTransactionalStorage`; `IOnDemandStateMachineScopeManager.SuspendTree` (many tests suspend with it; ask whether it is the planned host API); `SharedMemoryStreams.OpenRead`; `IPersistedDocumentId`; eight `Key` members (`InvokeUniqueId`, `OptionExternalQueueSize`, `OptionPersistenceLevel`, `OptionSynchronousEventProcessing`, `ParentSessionId`, `Sender`, `UnhandledErrorBehaviour`, `UriId`); `TypeInfo.StateMachine`. | Done once. **Keep the `forwardEntities` parameter of `StateMachineReader.Build` for now** (the user, 2026-12-22), though no production code passes it. Do 25 first: the only production calls of `RemoveTransactionalStorage` are in commented-out code. **Removing `Key` and `TypeInfo` members shifts the stored numbers:** storage written by an earlier build is misread, not rejected, because the version key itself moves. Both ends of a named pipe must be the same build. |
| 25 | Commented-out code: `StateMachinePersistingInterpreter.cs` (from about line 767 to the end of the class) and three blocks in `StateMachinePersistedContext.cs`. | Done once. |
| 26 | `OnDemandStateMachineHost` decides for the scope manager. It injects the same object twice (`ScopeManager`, `OnDemandScopeManager`), and calls `FindRoot` only to pass the root to `ReturnDueEvent(rootSessionId, sessionId, event, token)`. Make it `ReturnDueEvent(sessionId, event)`: the scope manager finds the root and returns `false` for an unknown machine. The host then needs no directory. | Done once (precedent: `TryDispatch`). Keep the warning 15653 for the event that is dropped. Follow-up: `OnDemandStateMachineDispatcher` does the same lookup before `ResumeTree`. `ResumeTree` should take any session of the tree and return `false` when the directory does not know it. |
| 27 | Restoring kept permissions is written three times: `PersistedStateMachineScopeManager.Resume` and `.Run` both restore or unregister, and on-demand `RestorePermissions` does it again. Use one method in the shared base. | Done once. |
| 28 | `TreeSuspended(sessionIds)`: the only directory (`LocalStateMachineDirectory`) ignores the parameter. It exists for a future shared directory. | Not done. Check the multi-instance plan (central storage) before removing it. |
| 29 | `PersistedStateMachineInvokeData` and `PersistedStateMachineRuntimeData` are the same class twice. They differ by one key and the base class (`StateMachineInvokeData`, `StateMachineRuntimeData`), and each has its own storage file. | Not done. Merging the storage changes stored data; sharing only the code does not. |
| 30 | Small redundancies: `PersistedExternalServiceController.ResumableExternalService` duplicates the base `ExternalService`; `IResumeExternalService` is a marker used as a flag and reads like `IResumableExternalService`; `SuspendRegistration` only wraps `CancellationTokenRegistration`; `LocalSuspendedEventScheduler.CompleteEvent` scans all kept events to find one. | `ResumableExternalService` removal done once; the rest not done. |
| 31 | `StateMachineTree` is lock-free at a high price: stage, arriving-event count and version packed in one word, `Members` replaced by CAS, a third flag for the timer. One `lock` costs the same per event. | Done once: one lock. Nothing outside the tree may be called while it is held: machine parts, delayed events, the logger and the host signal are called after release. The 121 tree, on-demand and shared-storage tests passed five runs in a row. |
| 32 | Single-use generics and bases: `IStateMachinePersistenceContext` (one class), `DataModelPersistingController` (one subclass), `EntityQueuePersistingController<T>` and `KeyListPersistingController<T>` (one instantiation each), `PersistedChannelHelper` (one sentinel). | Only `PersistedChannelHelper` was removed once. The others were judged not worth it: the controllers are tested with their own item types, and the interface is the seam of the replay tests. |

Not flagged on purpose: `IStateMachineDirectory` and `ISuspendedEventScheduler` have one class each, but they are the ports
for the multi-instance mode.

## Proposed order (2026-12-22, not agreed yet)

Commit the fixes first: they touch the same files as the cleanup.

1. 25, then 24 without `SuspendTree` and `forwardEntities`.
2. 21, 27, and 29 as shared code with both storage files kept.
3. 26 together with its follow-up in the dispatcher.
4. From 30 only `ResumableExternalService`, from 32 only `PersistedChannelHelper`.
5. 31 last and on its own: it carries the most risk.

Leave 22 and 23 (rejected by the user, and tied to it) and 28 (a shared directory may need the sessions).

## Known limitations

- The storage of an invoked state machine whose removal fails after it ended stays on disk for good. Only roots are recorded
  in the log of the host, so nothing names the partition later; the failure is the error record 15404 with the session.
  An operator removes the partition `sm-<session>` by hand. The user chose to keep this (2026-12-21); a fix would keep the
  record of the invoke in the parent until the removal succeeded.
- A check point that cannot be written ends the state machine with `CheckPointFailedException`. A root keeps its
  registration and storage and is resumed by the next start of the host from the check point written before (warning
  15409); until then it does not run. An invoked state machine is not kept: its parent gets `error.invoke`.
- A state machine with an action given as code has no definition the storage can keep. The host that resumes it registers
  the same `IStateMachine` in its container, and the resumed machine takes it instead of the stored definition; a host
  without it fails to resume the machine with `PersistenceException`. Nothing checks that the registered machine is the
  one that was kept. A container with an `IStateMachine` gives it to every machine it resumes, so such a host runs one
  machine definition.

- External events and due delayed events are delivered at least once. An external event stays in the queue storage
  until the context has written, with its check point, the number of the events read (`PersistedEventQueue.ConsumedEvents`);
  a resume reads the events after that number again, so an event whose processing was not written is processed twice.
  The cells of processed events are removed with the next event stored, not by a write of their own. A due delayed event
  leaves the storage after its send has ended: a process that ends during the send sends it again after the resume, and a
  removal that fails is the warning 15802. A send that failed is not tried again.

## Lessons from the first attempt

- Do the items one at a time, each in a small, verified step, and let the user see each step. The first attempt went on into
  22 and 23 without agreement and had to be undone as a whole.
- The user edits the same files during the session, `StreamStorage` and the interpreter replay among them. Read
  `git diff` before each item, and leave alone an item whose files the user is changing.
- `Resources.Designer.cs` must not be edited. A resx entry that becomes unused (for example
  `Exception_TheStreamIsCurrentlyBeingReadFromOrWrittenTo` after 23) has to be deleted in Visual Studio.
- Fixes for the defects found in the same review were a separate task, now done (see the current state). Do not mix a
  cleanup into them.
