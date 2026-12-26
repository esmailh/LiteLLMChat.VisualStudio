# Phase 2 remediation plan

Source inspected before implementation: WorkflowStore.cs (SaveCore 43–88, leases 90–98,
LoadLastValid 100–112, Load 139–165), WorkflowScheduler.cs (dispatch 125–141, completion 92–99,
retry 150–190, controls 37–71), WorkflowSnapshot.cs, WorkflowContracts.cs, MultiAgentCoordinator.cs
(timer saving 55–83), ExtensionServices.cs constructor/Dispose, LiteLlmPackage.cs InitializeAsync/Dispose,
ChildAgentView.cs and ChatControl.xaml.cs /multi integration. Existing audit covers editing/terminal/undo.
Graph generation remains stale; use current source for the changes below.

| Gap | Existing behavior/root cause | Proposed change/dependencies | Tests and acceptance |
|---|---|---|---|
| Attempt identity/history | Scheduler ExecuteAsync overwrites Attempts; context only contains ordinal; recovery resets ordinal | Persist append-only attempt records with unique execution ID, previous attempt ID, agent role, timestamps, status and result; expose ID on context. Validate identity uniqueness and terminal consistency. Bound history. | Real store reload after transient retry; IDs differ, results and timestamps retained; stale CAS rejected |
| Durable completion | completion loop changes state and immediately dispatches; coordinator timer is outside dispatch authority | Optional durable store on existing scheduler; acquire execution lease before revision validation; commit before execution and dependency release. Stop/cancel/drain on storage failure; never continue with uncommitted state. Remove timer on this adapter. | A/C restart after persisted success preserves parent; J block store write and assert dependency not invoked; E second scheduler denied |
| Checkpoints | none; chat checkpoints unrelated | Store immutable validated snapshots at scheduling boundaries, separate bounded directory; commit reference with workflow state. Must define multi-file crash ordering and orphan handling before activation. | immutable bytes; corrupt/missing newest, latest valid selected; pending |
| Discovery/classification | Load maps running to interrupted; no scanning; old roots absent | Bounded discovery at extension package startup; classify complete/safe/reconcile/cannot recover; no command replay. Validate identity/attempt/checkpoint/artifacts. Persist explicit decisions. | fresh host instance, B interrupted no automatic dispatch; unsupported legacy identity surfaced |
| Concurrent resume | store exposes file lease but scheduler never holds it | scheduler lifetime exclusive file lease plus revision compare under lease, no distributed lock; OS releases on process exit | E two scheduler instances one execution; stale snapshot cannot schedule |
| Pause/cancel/retry | memory controls, periodic save; retry history lost | persist control before acknowledging; cancel drains in-flight attempts; retry start/end saved with distinct IDs; failed saves fail closed | F cancellation restart; G transient retry/reload; pause pending dependent remains undispatched |
| UI/reconciliation | live pause/resume only; no recovery service | existing WPF rows/buttons connected to validated recovery service, originating workspace/session; explicit uncertain-task decision, no completed-task reset | UI boundary not reachable by Core tests; Core action/service tests plus manual VS validation required |
| Worktree | only AgentWorkspaceBinding file policy, no Git provisioning/ownership | BLOCKED: repository/base/branch ownership and lifecycle records do not exist. Do not fabricate metadata, recreate or delete | H BLOCKED; ownership infrastructure is Phase 1 dependency |

Storage is reusable for local whole-snapshot transactions and OS file leases. Its revision check can reject
stale writes. It is not by itself a workflow transaction: every dispatch boundary must be under scheduler
control. Backup rollback may lose knowledge of completed external effects and must require reconciliation.
No exactly-once external side effects are promised. Legacy snapshots lack historical identity and cannot
be assigned invented verified execution records. New additions must preserve enum values and v1/v2 reads.

Implementation order: attempts -> builds/tests -> durable scheduler boundaries/lease -> builds/integration
tests -> checkpoint protocol -> tests -> discovery/classification -> tests -> controls -> tests -> UI.
At every gate unresolved failure stops advancement. Do not change the read-only public /multi policy,
ordinary chat, native Claude persistence, or Phase 1 workspace permissions. No new packages/database.

Acceptance is the user-defined Definition of Done, not merely serialization. Every unimplemented item
stays NOT_IMPLEMENTED and overall PHASE 2: NOT COMPLETE while worktree recovery is blocked.
