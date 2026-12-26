# Phase 2 test matrix

## Latest verified remediation result (supersedes historical runs below)

Four individual projects built in Debug and Release, all eight invocations exit 0. Both complete test
assemblies executed: **1290 passed / 0 failed / 0 skipped each**. TRX files:
`C:\Users\Hatami.Esmaeil\AppData\Local\Temp\opencode\phase2-results\phase2-Debug.trx` and
`phase2-Release.trx`. `git diff --check` also passed before the final documentation update.

| Scenario | Actual test / injection | Actual result and limitation |
|---|---|---|
| A/C | WorkflowRecoveryIntegrationTests.RestartAfterCommittedCompletionNeverRepeatsParent | PASS; fresh recovery/store/scheduler completes only dependent; setup constructs committed-parent snapshot, not a shutdown process |
| B | WorkflowProcessCrashTests.TerminatedProcessReleasesLeaseButNeverAutoResumesItsRunningTask(false) | PASS; real PowerShell process runs real scheduler/store; named event after executor entry, forced process termination; fresh service requires reconciliation |
| C extension | same theory (true) | PASS; parent durably completed, child running at forced termination; explicit reconciliation executes only child. Exact kill between parent commit and child dispatch not injected |
| Dependency boundary | DurableSchedulerIntegrationTests.DependentObservesPersistedParentCompletionAndAttempt | PASS; dependent executor reads parent's committed success and attempt from actual disk |
| D | WorkflowDurabilityTests.CorruptPrimaryPreservesLastValidBackupWithoutRepairingDisk | PASS; backup survives, corrupt primary not repaired or overwritten; full corrupt workflow execution intentionally disabled |
| E | DurableSchedulerIntegrationTests.CompetingSchedulerCannotDispatchWhileOwnerRuns | PASS; second scheduler denied real OS lease while first executor awaits controlled signal |
| F | DurableSchedulerIntegrationTests.CancellationDrainsActiveExecutionAndSurvivesFreshStore | PASS; cancellation reaches executor token, pending dependent never starts, fresh store preserves cancellation |
| G | DurableSchedulerIntegrationTests.RetryAttemptsAreCommittedBeforeNextInvocationAndSurviveRestart | PASS; real scheduler and disk records, fresh store retains both attempts; no kill during backoff |
| G explicit | WorkflowRecoveryIntegrationTests.ExplicitPermanentFailureRetryPreservesAttemptAndCannotRepeatCompletedTask | PASS; explicit retry retains failed history and cannot retry terminal success |
| H | Worktree ownership absent | BLOCKED, no fabricated recovery or worktree mutation |
| I | WorkflowDurabilityTests.LegacySnapshotCanBeExplicitlyMigratedWithoutChangingTaskState | PASS; v1 -> v2 whole-record update; future version validation remains existing snapshot validator |
| J | DurableSchedulerIntegrationTests.FailedCompletionWriteNeverDispatchesDependentAndRetainsUncertainExecution | PASS; real exclusive write-lock prevents completion save; dependent never invoked; fresh load interrupted |
| Pause | DurableSchedulerIntegrationTests.PausePersistsBeforeAcknowledgementAndResumePreservesResults | PASS; actual disk shows Paused before return, pending child not dispatched |
| Checkpoint | WorkflowCheckpointTests.ImmutableCheckpointsDetectCorruptionAndSelectValidState | PASS; earlier bytes unchanged, digest detects modified content, missing reference refused, valid older checkpoint selected for inspection |
| Identity | WorkflowRecoveryIntegrationTests.MissingCheckpointOrMismatchedWorkspaceNeverAuthorizesResume | PASS; no execution authorized |

Failures encountered, not suppressed: earlier two scheduler regressions (invalid Run poisoned cancellation;
writer bypass) corrected. Checkpoint fallback initially failed to catch InvalidDataException; corrected.
Browser credential File.Replace intermittently failed again (1289 passed / 1 failed), with no browser
production change; subsequent full Debug and Release runs passed. Earlier SkillStorage File.Replace also
failed once. Environmental/filesystem root cause is NOT established. No assertions were weakened.

Real IDE interactive recovery UI, VS shutdown/relaunch with this build, provider-backed recovered child
execution, crash during retry backoff, and exact post-parent-commit/pre-dispatch kill are NOT VERIFIED.
No updated VSIX was installed. Do not equate the automated suite with those unexecuted tests.

## Remediation run (supersedes the pending baseline below)

Step 1: four Debug project builds exited 0. First suite run: 1275 passed, 2 failed. Failures:
BrowserCredentialsTests.Save_WithAnEmptyUsernameKeepsTheStoredUsernameForAReauthenticationForm threw
IOException during File.Replace; no production browser change was made. OrchestrationStoreTests assumed
only one file in a directory now containing backups/locks; updated to target the exact snapshot and assert
backup presence. Rebuilt tests and reran full suite: **1277 passed, 0 failed, 0 skipped**.

`WorkflowAttemptIntegrationTests.RetryRetainsDistinctExecutionResultsAcrossFreshStoreLoad` passed in that
run. It uses actual scheduler and real WorkflowStore, retaining both transient and successful results, IDs,
timestamps and retry relationship. It does not prove crash-safe retry boundaries.

Step 2 build/full-suite invocation is currently background shell sh_2980aa414001PTeFHNsqULHL7x. Results
have NOT been received. Do not mark the following new tests as passed until completion notification:

| Scenario | Test | Setup / injection | Expected | Actual |
|---|---|---|---|---|
| Dependency durability | DependentObservesPersistedParentCompletionAndAttempt | Real scheduler/store; dependent reads disk before its body | parent successful and attempt ID on disk | Pending |
| J / B boundary | FailedCompletionWriteNeverDispatchesDependentAndRetainsUncertainExecution | Hold actual store write-lock after executor entered, release executor | save fails, dependent never called, fresh load interrupted | Pending |
| E | CompetingSchedulerCannotDispatchWhileOwnerRuns | first execution blocked on signal; second scheduler starts | second owner IOException; first completes | Pending |

No real process termination test, recovery UI, immutable checkpoint integration or mandatory A–J full
acceptance has been verified. Worktree H remains BLOCKED, no ownership infrastructure exists.

No Phase 2 tests have yet been reported as passed. The four-project Debug build and full xUnit assembly run
were launched; the shell exceeded its foreground timeout and remains running in the background. Await the
completion notification before recording results. Do not start a duplicate build/test invocation.

New real-filesystem storage tests in `WorkflowDurabilityTests`:

| Test | Boundary | Current result |
|---|---|---|
| SeparateStoreInstancesRejectStaleUpdates | Revision/CAS and new store reload | Pending execution result |
| LegacyWriterCannotOverwriteVersionedState | Legacy/versioned compatibility | Pending |
| CorruptPrimaryPreservesLastValidBackupWithoutRepairingDisk | Corrupt primary, backup, refused overwrite | Pending |
| ExecutionLeaseExcludesSecondOwnerAndCanBeReleased | Exclusive ownership handles | Pending |
| PartialTemporaryWriteDoesNotReplaceCommittedSnapshot | Incomplete temporary write | Pending |
| LegacySnapshotCanBeExplicitlyMigratedWithoutChangingTaskState | v1 -> v2 | Pending |
| DuplicatePropertiesAreNotAcceptedByLegacyLoad | Untrusted JSON | Pending |

These are storage integration tests, NOT end-to-end scheduler crash/recovery tests.

Mandatory A normal restart, B crash during task, C crash after completion, E concurrent scheduler resume,
F cancellation restart, G retry restart, H worktree loss, J failed completion commit: NOT IMPLEMENTED as
Phase 2 integrated scenarios. D corruption and I schema migration have partial storage tests only.
No real subprocess termination, new recovery UI, restart-resume or Visual Studio end-to-end test has run.
Existing Core recovery tests are not a substitute for the missing scheduler durability boundary.

Definition of Done remains unchecked: complete state, graph recovery, no repeated completed work,
classification, corruption recovery, extended transitions, immutable checkpoints, concurrent resume,
durable cancellation/retries, worktree validation, recovery UI, mandatory scenarios, compatibility and
absence of known data-loss risk. Store enhancements alone do not satisfy these requirements.
