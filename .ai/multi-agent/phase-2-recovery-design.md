# Phase 2 recovery design and implemented boundary

## Current remediation status — PHASE 2: NOT COMPLETE

Latest implementation supersedes baseline notes below. Real Debug and Release full suites both passed
1290 tests. New functionality:

- Whole-run file ownership and revision checks in scheduler; immutable checkpoint before each meaningful
  scheduler commit. Each checkpoint has ID, schema, timestamp, workflow, full state and SHA-256 accidental
  corruption digest. It is not authenticated against a malicious local editor. Task/execution IDs live in
  its snapshot. Corrupt/missing references disable resume; latest-valid scanning is inspection-only.
- WorkflowRecovery discovers the current conversation's store, validates identity/checkpoint, classifies
  every task, preserves successful results and requires explicit uncertain-outcome authorization. Decisions
  persist with revision and checkpoint. Cancel and eligible explicit retry use exclusive ownership. Retry
  cannot exceed configured total history budget; exhausted interrupted tasks cannot rerun.
- ChatControl.WorkflowRecovery.cs displays objective/time/counts/warnings/classification and expandable
  history/results. Actions call the real recovery service and coordinator. Resume never invokes planning
  or blindly repeats complete tasks. Read-only adapter and original permission scope remain mandatory.
- Detection runs when the chat window loads for its active conversation; it is NOT an all-conversation
  package-startup inventory. Lazy package loading means no guarantee of scan at IDE process startup.

Remaining gaps: interactive IDE validation; all-scope startup inventory; complete provider/model execution
metadata and separate large artifacts; exact postcommit crash injection; retry backoff crash recovery;
new requested extended state enum and centralized recovery transition validation (recovery currently
performs guarded state rewrites). Failed terminal records remain inspectable, never auto-retried.
No independent verification engine was added; a persisted successful investigation is not independent
verification of software changes. No worktree recovery because worktree ownership does not exist.

No guarantee of exactly-once external side effects. Cancellation is cooperative and drain can wait for a
non-cooperating executor. Immutable snapshots duplicate bounded content and stop at 2048 checkpoints per
workflow; no automatic deletion/retention policy removes user state. Checkpoint orphans may occur before
failed commits and are never execution authority. No completion claim for entire Phase 2.

## Remediation changes (latest)

Attempts now carry a unique execution ID, prior-execution link, logical agent identity, ordinal, start/end,
state and structured result. New attempts append; recovery marks active attempts interrupted without
discarding previous results. Context exposes ExecutionId. Store migration accepts old missing history
without inventing historical evidence. One integration test passed; broader crash guarantees remain pending.

Scheduler now accepts the existing WorkflowStore, takes its execution lease, revision-checks before work,
and commits workflow/assignment/attempt start/attempt finish/task completion/final state boundaries. A
failed commit latches a failure, cancels and drains invocations, and prevents further dispatch. Public
/multi now supplies that store, conversation and root; its periodic warning-only timer was removed.
Pause and cancellation intent use the same boundary. These changes are IMPLEMENTED_NOT_VERIFIED pending
the active Step 2 build/test run. No durable recovery UI or immutable checkpoint protocol exists yet.

The original design notes below describe the earlier baseline where explicitly superseded here.

Status: INCOMPLETE. Existing WorkflowStore is extended, not replaced. No database or event journal added.

Implemented storage APIs (verification pending):

- `SaveVersioned`: whole-record compare-and-swap using persisted Revision. Version 1 upgrades explicitly
  to version 2 without rewriting task states. Legacy Save refuses an existing version-2 record.
- Short-lived exclusive file handle coordinates writers across store instances/processes. Whole-workflow
  `AcquireExecutionLease` is a separate exclusive handle intended to remain held throughout scheduling.
- Write unique temp, flush to disk, read/validate serialized snapshot, atomically replace retaining `.bak`.
- `LoadLastValid` can read backup after invalid/missing primary, reports fallback explicitly, does not repair
  disk or grant execution permission. A corrupt primary continues to prevent saving. Backup is for inspect
  and reconciliation, not silent rollback/replay of external effects.
- Duplicate JSON properties are rejected in the common reader; unknown properties and unsupported versions
  are rejected. Path IDs and reparse-point ancestors remain validated.

Version 2 adds Revision, ConversationId, WorkspaceRoot, CreatedUtc. Identity fields are not yet populated
by the coordinator; no workspace validation or resumed execution is granted from them. They are schema
integration points, not proof of complete workflow persistence. Provider credentials are not added.

Not implemented: scheduler binding to revision saves/lease; durable boundary checkpoints; artifact store;
attempt IDs/history; startup discovery/classification; reconciliation decisions; recovery UI; durable retry,
pause/cancel acknowledgement. Current coordinator still uses legacy version-1 periodic saving. Ordinary
single-agent and Claude behavior is unchanged by these storage APIs.

Worktree support is absent. No replacement worktree is created and no uncertain/user directory is deleted.
Per-task worktree recovery must remain unsupported until ownership and repository/base identity exist.

Risk: local atomic replacement/Flush(true) does not guarantee recovery from hardware loss or every filesystem
power failure. File handles protect cooperating local processes. External side effects cannot be exactly-once
without an external idempotency contract. A lock alone is not protection unless every scheduler acquires it.
