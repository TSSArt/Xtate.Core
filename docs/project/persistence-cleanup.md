# Persistence cleanup of Xtate.Core

Working notes for the cleanup of `src/Xtate.Core/src/Xtate.Core/Persistence` (basic and on-demand persisting). These notes
came from a review on 2026-12-20. Paths are relative to that folder unless they start with `src/`.

## Current state (2026-12-22)

- The defects found in the review are fixed, on top of `e503a337`: the former repro tests (`*DefectTest`) run and pass, the two cycle tests in
  `StateMachinePersistedContextCycleDefectTest` among them.
- The cleanup is done on top of the fixes: 21, 24 (without `SuspendTree` and
  `forwardEntities`), 25, 26, 27, 31, and from 30 and 32 the parts named there.
- Open by decision: 22, 23, 28, 29, and the rest of 30 and 32.
- The stored numbers of `Key` and `TypeInfo` moved, with the fixes and with 24: storage written by an earlier build is
  misread, not rejected, because the version key itself moved. A named pipe does not depend on them any more: its messages have a format of their own
  (`DataModelConverter.ToBinary`). `Key.Message`, `Key.Exception` and `TypeInfo.Message` lost their last use with it and are left,
  because removing them moves the numbers again.
- Found and left: 24 of the 25 persisted node classes write `Key.DocumentId`, which production code needs only where `StateMachineReader.ForwardExecEntity`
  reads, for `PersistedRuntimeExecNode`. Removing the other writes changes the stored layout.
- Found in the review of the cleanup and left:
  - The warning 15401 (`PersistedStateMachineScopeManager.Forget`) does not say any more that the machine is unregistered.
  - `OnDemandStateMachineScopeManager.InThisHost` now covers `Forget` too: a locked storage of the directory would be told as a
    machine in another host.
- Two tests fail now and then, without the cleanup too: `PersistedInvokesKeptTest` (about 1 run in 100 under load: it suspends
  the host when the machine handled `done.invoke`, which may be before the end of the invoke is written, so the invoke runs
  again) and `MachineLifecycleLogTest.HostDisposedWhileAMachineRuns_DisposesWithoutAFailure` (cause not known).

## Cleanup items

The numbers are those of the review.

| # | Item | Notes |
| --- | --- | --- |
| 21 | `PersistedExternalServiceScopeManager` hand-rolls a record log (`Operation`, `Add`/`Remove`/`SetState` keys, `_record`, three rollback blocks, its own shrink). Move it onto `RecordLog`, as the four other journals are. | **Done.** Same stored layout, rollback on a failed write, compaction and numbering. |
| 22 | Persistence levels: the 24 `Enter`/`Exit` overrides, `StateBagKey` and `MethodState` (~500 lines) would reduce to one "entered" flag, and `PersistenceLevel` to on/off. | **The user rejected removing the level types.** Keep the levels. |
| 23 | Checkpoint levels in the storage: `StreamStorageWithRollback` is used only in a dev test, and production opens with `int.MaxValue`. `CheckPoint(int level)` → `CheckPoint()`, and `Shrink` loses its tail copy. | Tied to 22: the replay at the finer persistence levels relies on levels that a reopen can roll back. Do not do it without the user's agreement. |
| 24 | Dead code, used only by tests: `PersistedRouterEvent`; `DefaultTransactionalStorage` and its `For<ITransactionalStorage, string>` registration with the null-partition paths; `IStorageProvider.RemoveTransactionalStorage`; `IOnDemandStateMachineScopeManager.SuspendTree` (many tests suspend with it; ask whether it is the planned host API); `SharedMemoryStreams.OpenRead`; `IPersistedDocumentId`; eight `Key` members (`InvokeUniqueId`, `OptionExternalQueueSize`, `OptionPersistenceLevel`, `OptionSynchronousEventProcessing`, `ParentSessionId`, `Sender`, `UnhandledErrorBehaviour`, `UriId`); `TypeInfo.StateMachine`. | **Done, but for what the user keeps, though no production code uses it:** `SuspendTree` and the `forwardEntities` parameter of `StateMachineReader.Build` (2026-12-22); the storages without a partition (`partition` is `null`) and `RemoveTransactionalStorage` of `IStorageProvider`, `SharedMemoryStreams.OpenRead` with its `State`, and the `Ancestor` of the entities `StateMachineReader` restores, with `IPersistedDocumentId` (2026-12-23). `TypeInfo.RouterEvent` went too: nothing used it any more. |
| 25 | Commented-out code: `StateMachinePersistingInterpreter.cs` (from about line 767 to the end of the class) and three blocks in `StateMachinePersistedContext.cs`. | **Done.** |
| 26 | `OnDemandStateMachineHost` decides for the scope manager. It injects the same object twice (`ScopeManager`, `OnDemandScopeManager`), and calls `FindRoot` only to pass the root to `ReturnDueEvent(rootSessionId, sessionId, event, token)`. Make it `ReturnDueEvent(sessionId, event)`: the scope manager finds the root and returns `false` for an unknown machine. The host then needs no directory. | **Done,** the dispatcher too: `ResumeTree` and `ReturnDueEvent` take any session of the tree and return `false` when the directory does not know it. The host writes the warning 15653 for the event that is dropped. |
| 27 | Restoring kept permissions is written three times: `PersistedStateMachineScopeManager.Resume` and `.Run` both restore or unregister, and on-demand `RestorePermissions` does it again. Use one method in the shared base. | **Done:** `Restore` in `PersistedStateMachineScopeManagerBase`; each manager says in `Forget` what it drops. A resume through `Run` now writes the warning 15401 as well. |
| 28 | `TreeSuspended(sessionIds)`: the only directory (`LocalStateMachineDirectory`) ignores the parameter. It exists for a future shared directory. | Not done. Check the multi-instance plan (central storage) before removing it. |
| 29 | `PersistedStateMachineInvokeData` and `PersistedStateMachineRuntimeData` are the same class twice. They differ by one key and the base class (`StateMachineInvokeData`, `StateMachineRuntimeData`), and each has its own storage file. | **The user keeps them as they are (2026-12-23):** each class has its own code, without a shared helper type. |
| 30 | Small redundancies: `PersistedExternalServiceController.ResumableExternalService` duplicates the base `ExternalService`; `IResumeExternalService` is a marker used as a flag and reads like `IResumableExternalService`; `SuspendRegistration` only wraps `CancellationTokenRegistration`; `LocalSuspendedEventScheduler.CompleteEvent` scans all kept events to find one. | `ResumableExternalService` is **removed**; the rest is not done. |
| 31 | `StateMachineTree` is lock-free at a high price: stage, arriving-event count and version packed in one word, `Members` replaced by CAS, a third flag for the timer. One `lock` costs the same per event. | **Done:** one lock. Nothing outside the tree is called while it is held, but the clock and the timer. |
| 32 | Single-use generics and bases: `IStateMachinePersistenceContext` (one class), `DataModelPersistingController` (one subclass), `EntityQueuePersistingController<T>` and `KeyListPersistingController<T>` (one instantiation each), `PersistedChannelHelper` (one sentinel). | `PersistedChannelHelper` is **removed**. The others were judged not worth it: the controllers are tested with their own item types, and the interface is the seam of the replay tests. |

Not flagged on purpose: `IStateMachineDirectory` and `ISuspendedEventScheduler` have one class each, but they are the ports
for the multi-instance mode.

## Several hosts

`InMemoryMachineRepository` of the tests is a directory and a scheduler that several hosts share, with the rules a central
service has to keep; `HostsWithCentralRepositoryTest` runs two and three hosts on it. The service is `Xtate.StateMachineRepository`, a process around the library `Xtate.Repository.Server`
(`src/Xtate.Repository.Server/README.md`), and what the machines store is
on a server of its own that asks it, `Xtate.StateMachinePersistence` (user, 2026-12-30). Their clients in the host are
`Xtate.StateMachineRepository.Client` and `Xtate.Persistence.Client`, which `Xtate.Xtx` uses when its settings name the two.

- A tree is registered at the host that claimed it last (user, 2026-12-29). The server knows a host by its name and keeps its
  addresses for the others. The tree is free again when the host tells that it left (`TreeSuspended`, `ResumeFailed`, `MachineEnded`). After 30 seconds of silence any host may claim it, and until
  one does it stays registered where it was.
- The service takes writes, removals and messages about a state machine only from the host it is registered at. So the same
  machine may run in two hosts for a while, when one of them does not reach the service, and what it keeps stays whole. What it
  sends to others in that time may be sent twice.
- A host that is back is told which of its trees are not its own any more (`ReadLostTrees`), and suspends them. A refused write
  (`StorageLockedException`) stops the tree at once, too, and is no error event for the machine. Nothing is removed, and no exit
  steps run (warning 15614), unless the old copy was destroyed or came to its end before: whoever waits for it then gets
  `StateMachineInAnotherHostException`. The service offers a tree to a host only after its old copy left.
  One case is left: a machine of the old copy that sends an event to another machine of its tree gets `error.communication`.
- A host that starts gets the trees registered at it first: they are of an earlier process there. The same holds for a
  tree the host left while the service did not hear it.
- A state machine that writes while the service is not reached leaves the memory with its tree (`CheckPointFailedException`); its
  host resumes it when it is back, or another one after the 30 seconds. A delayed event or an invoke it starts in that time gives
  it `error.communication`, as any failure of the storage does.
- A host that claimed the tree of a lost one and cannot resume it gives it back to the lost one.
- **Each host needs a name and an address of its own.** Two processes with one name (one key) are one host for the service, and
  spoil what the other one keeps; so is an old process that hangs while a new one has its name. Behind one address, such as that
  of a load balancer, an event for a machine of one host goes to the other one.
- The state has to be in a storage that asks the service: files in a shared folder do not know who may write.
- An unfinished tree goes to any host that reads `ReadUnfinishedTrees`; a delayed event that is due goes to the host that has
  the tree, or to any host when the tree sleeps.
- A host claims a root before it opens its storage, so another host that wants it meanwhile learns where it is. A start that
  fails before the root is in its tree gives the claim back (`ResumeFailed`), and the suspend of the host waits for that.
- A host that finds nothing kept of a root tells `ResumeFailed` with `nothingKept`, not that the machine ended: its folder may
  be set wrong. The directory of a single host forgets the tree then; one that several hosts share does so only when
  they share the storage too. The service relies on that and forgets the tree, unless a lost host may still have it. A root with
  `PersistenceLevel.None` whose lost host never comes back stays there for good.
- A due event of a tree a host could not resume is free for another host at once, and for the same host after a minute. A
  host tries an event it still has again after a minute, whatever the failure was.
- A failed read of the unfinished trees or of the due events is repeated each second. A host that is suspended, stopped or
  disposed reads neither.
- A host started at the address of a lost one does not send events to itself while the directory still names the lost one:
  over HTTP the sender gets 503, over a pipe a failure.
- A tree whose check points keep failing is unfinished again each time: the service offers it after a growing delay, up to 5 minutes.

## Known limitations

- The storage of an invoked state machine whose removal fails after it ended (error record 15404 with the session) stays until its
  root ends: it is a section in the partition `sm-<session of the root>`, which is removed as a whole, after the last state machine
  of the tree left the memory.
- A check point that cannot be written ends the state machine with `CheckPointFailedException`. A root keeps its
  registration and storage and is resumed by the next start of the host from the check point written before (warning
  15409); until then it does not run. An invoked state machine is not kept: its parent gets `error.invoke`. In a host on
  demand the whole tree is suspended, whichever of its machines failed, and is unfinished (warning 15613): an event resumes it,
  the next start of the host, or any host that shares the directory. All its machines go on after the resume.
  **Open defect:** without the on-demand mode the machines the root invoked are destroyed, and the resumed root gets `error.invoke`. Repro:
  `ContextCheckPointFailureDefectTest.CheckPointOfAParentFails_TheMachineItInvokedGoesOnAfterTheResume`, ignored.
- A destroy wins over a failed check point: the machine runs its exit steps and is not kept (warning 15253).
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
- `Resources.Designer.cs` must not be edited. A resx entry that becomes unused has to be deleted in Visual Studio.
- Fixes for the defects found in the same review were a separate task, now done (see the current state). Do not mix a
  cleanup into them.
