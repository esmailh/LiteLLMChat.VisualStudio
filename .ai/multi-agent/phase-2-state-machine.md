# Phase 2 state machine status

Remediation update: existing enum values remain unchanged. Durable scheduler now commits assignment,
attempt start/end, task completion and workflow terminal state before dispatch progression. Pause persists
before acknowledgement. Cancel first persists intent then signals and drains; final terminal state is
persisted before RunAsync returns. Storage failure cancels/drains and propagates an error, never a success.
Recovery actions use exclusive ownership, identity/checkpoint checks, durable decisions and revision-CAS.
Successful/cancelled tasks are not reset. Explicit failed-task retry is restricted by retained execution
history and configured MaxRetries. Blocked unstarted tasks may be released after explicit retry. The full
requested extended states and centralized transition validation for recovery are still NOT IMPLEMENTED.

The requested extended state machine is NOT IMPLEMENTED. Numeric values of the existing enums are
unchanged. Existing enforced transitions are in `WorkflowTransitions` in WorkflowContracts.cs.

Workflow: Pending -> Running or Cancelled; Running -> Paused, Interrupted, Verified, Unverified, Failed,
Cancelled; Paused -> Running, Cancelled, Interrupted; Interrupted -> Pending, Cancelled.
Task: Pending -> Running, Cancelled, Blocked; Running -> Succeeded, Failed, Cancelled, Interrupted;
Interrupted -> Pending. Completed/Succeeded tasks have no outbound transition. Failed and cancelled tasks
cannot silently restart. Dependencies must all be Succeeded before execution. Snapshot validation rejects
completed workflows with unfinished tasks and executed tasks with unsuccessful dependencies.

Recovery currently changes saved Running tasks to Interrupted and requires explicit Core Resume; it does
not classify uncertain effects in a UI, and resets interrupted attempt counts. That behavior is not a
production retry history contract. No implementation of Created/Planning/Waiting/Recovering/NeedsAttention,
Ready/NeedsRecovery has been claimed. Verified still depends on host evidence, not independent review.

Required next boundary: each scheduling transition must be durably committed before visibility or dependent
release; a persistence failure must cancel/drain active work without releasing dependencies. This has not
been wired into the scheduler. Do not equate store-level atomicity with scheduler-level durability.
