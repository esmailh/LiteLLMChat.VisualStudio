# Phase 2 persistence audit

Status: audit complete; production recovery acceptance is not yet satisfied.

## 1. Existing architecture

`MultiAgentCoordinator` plans a read-only DAG, invokes `WorkflowScheduler`, and runs children through
`AgentHarness`/`ChildAgentView` with private histories, sessions and clients. The scheduler owns dispatch,
dependency checks, cancellation and bounded transient retries. It copies definitions and results. Its
in-process workspace gate prevents shared writers but does not confer cross-process execution ownership.
`AgentExecutionScope` enforces explicit tool permissions. The opt-in `/multi` adapter grants only readers.
The recent writable file-tool binding is not enabled by this adapter and does not implement Git worktrees.

## 2. Current persistence mechanism

`WorkflowStore` stores version-1 JSON under LocalAppData/LiteLLM.VisualStudio/workflows/conversation-id.
It bounds reads, validates snapshots, writes a unique sibling temporary file, Flush(true), then replaces
the destination. It rejects reparse-point ancestors. Locks are per store instance, not cross-process.
The coordinator saves initially, on a one-second DispatcherTimer, and in finally. There is no database.
`ChatSessionStore` independently owns solution-scoped conversations; its atomic file replacement is not a
transaction spanning workflows. Do not mix workflow state into conversation normalization/truncation.

## 3. Survives restart today

Last saved objective, role configuration, task graph/instructions/timeouts/retry limits, task state and
aggregate attempt count, final structured result/evidence/findings, workflow state/update time. A valid
saved Running task is changed to Interrupted on load. Completed tasks are preserved. Core explicit Resume
reruns interrupted tasks, never completed tasks. Loading alone never executes a task or tool.

## 4. Lost or absent

Up to one timer interval of completions/assignments; per-attempt IDs/history and diagnostics; exact model,
agent/session and workspace identities; creation/start/completion times; pause/cancel acknowledgement
durability; artifact/checkpoint references; integration decisions. No durable execution owner, revision/CAS,
backup snapshot or startup recovery listing/UI exists. Child full histories are intentionally not saved.
Undo is in-memory edit history, not workflow recovery. Conversation compaction checkpoints describe chat
history, not execution progress. Worktree/branch tracking does not exist and must not be fabricated.

## 5. Existing transitions

Workflow: Pending -> Running/Cancelled; Running -> Paused/Interrupted/Verified/Unverified/Failed/Cancelled;
Paused -> Running/Cancelled/Interrupted; Interrupted -> Pending/Cancelled. Task: Pending -> Running/
Cancelled/Blocked; Running -> Succeeded/Failed/Cancelled/Interrupted; Interrupted -> Pending.
Dependency execution requires Succeeded parents. Verified is an adapter-supplied result field, not proof
from an independent verifier. Scheduler requires success of every task before workflow completion.

## 6. Failure scenarios

- Crash after a child completes but before timer: completed work is lost and may be rerun.
- Dependent can start before predecessor success reaches disk.
- Save failure draws a warning while execution continues, releasing uncommitted dependencies.
- Two IDEs/store instances can overwrite state and resume the same workflow.
- Corrupt primary has no last-valid backup; stale completion can replace terminal cancellation.
- Retry attempts overwrite prior evidence; recovery resets interrupted attempt count.
- Startup creates ExtensionServices on package load, but scans no workflow store. AsyncPackage is lazy,
  not guaranteed to load at IDE process start. Dispose tears down services without workflow ownership.
- Cancellation is cooperative. Arbitrary external effects cannot have exactly-once semantics locally.
- Missing artifacts/workspace cannot be detected because their identity is absent in old records.

## 7. Required changes

Reuse WorkflowStore and scheduler: add revision-checked durable writes, last-valid backup, strict JSON,
exclusive per-workflow process lease, and orchestrator-owned boundary saves. Persist execution identity,
attempt history and workspace/conversation context. Stop dispatch on any failed boundary save; drain active
children with cancellation and retain their previously durable Running classification for reconciliation.
Load old version-1 records conservatively; never invent missing identity/verification. Add safe discovery
and classification before exposing explicit recovery actions. No replay of persisted commands.

## 8. Implementation plan and gates

1. Storage/schema and migration: version-2 metadata, revisions, backups, strict input and ownership lease.
2. Scheduler: commit before dispatch and dependent release, immutable boundary checkpoints, attempt IDs,
   durable pause/cancel/retry and no automatic rerun of uncertain attempts.
3. Recovery: validated classifications, artifact/workspace checks, explicit reconciliation, startup scan.
4. Existing WPF UI: inspect/resume/cancel with same tool policy and original conversation identity.
5. Real-filesystem scheduler integration tests with injected write failures, restart and two owners;
   process termination tests where feasible. Record unsupported cases explicitly.

Do not enable writable agents or worktree integration in this phase. They are unfinished prerequisites.
Do not declare completion without integration tests and UI wiring for the supported read-only workflow.

## 9. Risks and compatibility

Preserve numeric enum values and ordinary single-agent/Claude paths. No new package (net48 VSIX binding
constraints). JSON is plain local data and may contain sensitive task output, but never provider secrets.
Local file replacement plus flush is not a promise against disk loss/power failure on every filesystem.
File locks protect cooperating local processes, not hostile actors. Checkpoint retention must be bounded
without deleting user artifacts. Legacy snapshots cannot establish workspace identity and need attention.
Persisted success remains model-reported unless actual independent verification evidence is recorded.

Evidence: current source of WorkflowContracts/Scheduler/Snapshot/Store, MultiAgentCoordinator,
ChildAgentView, AgentHarness, AgentExecutionScope/WorkspaceBinding, EditTools, ContextTools, TerminalTools,
CommandExecutor, BackgroundShells, BrowserTools, ChatSessionStore, ExtensionServices, ChatControl and
LiteLlmPackage. Graph generation 2026-12-21T06:54:41Z is stale for new/modified orchestration; this audit uses
direct source checks, not graph completeness claims.
