# Phase 2 final reliability remediation

Status: IN PROGRESS — NOT COMPLETE. This document supersedes neither retained TRX nor diagnostic evidence.

## Latest requested final acceptance run — NOT ACCEPTED

All eight individual Debug/Release project builds succeeded. Full Debug run: 1301 passed, 1 failed,
0 skipped. Full Release run: 1302 passed, 0 failed, 0 skipped. Retained TRX:
phase2-acceptance-final-Debug.trx and phase2-acceptance-final-Release.trx in phase2-results.

FAIL: BrowserCredentialsTests.Load_IgnoresADamagedFileInsteadOfThrowing, IOException
"Unable to remove the file to be replaced", BrowserCredentials.cs:144 File.Replace. Five targeted
BrowserCredentialsTests runs retained as phase2-filesystem-repro-1..5.trx: first 14 pass/1 fail (same
stack), remaining four 15/15 pass. This reproduces the filesystem issue independently of the broad suite.
Root cause still unknown; no speculative production fix or test weakening. Subsequent passes do NOT
invalidate failures. Final Debug acceptance is FAIL, overall Phase 2 NOT COMPLETE.

PASS: actual provider crash/recovery rerun using latest Release assembly:
phase2-provider-eeb87ee20b0644498279fcf43df3d3d7 under approved opencode temp root.
Parent execution b401d20ae7114912855aa7c1d4c694de, child 0e9656230d4a4bd4bac5bc1e6c60a26b;
actual tool calls, exact final markers, one attempt each and normal marker in both processes.

PASS: latest source VSIX built, installer exited 0 (phase2-final-package.log/phase2-final-install.log).
Previous test IDE 19068 closed normally, restarted current installed build as IDE 41860. Actual UI sent
and persisted exact PHASE2_LATEST_VSIX_OK response, turn f6efdf0c-b351-484c-995a-c86b77550bce.
Previously recovered real /multi workflow remains Unverified revision 16 with preserved history.
Evidence phase2-ide-acceptance/latest-vsix.txt. This is a final-build smoke, not an assertion that all
artifact/pause/retry/crash UI paths were reexecuted. IDE left open, no commit/push/publication.

## Actual Visual Studio /multi recovery acceptance (latest continuation)

Built/installed current VSIX (installer exit 0), launched actual VS 18 Insiders on repository solution.
No preexisting IDE process was running at start of this continuation. Controlled only the launched test
instances. Normal shutdown used except explicitly injected crash against the test host.

PASS: actual /multi planning, actual AgentHarness read-only tools and real deepseek-v4-flash provider.
- Workflow f8bb2a684d3b41bb846a5a90786981f9: two dependent investigations succeeded through README/AGENTS reads.
- Initial crash workflow bade9855171543ebbc87181141be9abe exposed a genuine product gap: coordinator
  created MaxRetries=0 so an interrupted invocation exhausted the execution budget. UI properly refused
  rerun, not treated as success. Record retained, not manually edited. Fixed coordinator to reserve one
  bounded rerun for new /multi tasks; explicit reconciliation still required.
- New actual /multi workflow efbd87454b4249378e49250e22add242 created through composer, MaxRetries=1.
  IDE 34568 forcibly terminated while t1 running and t2 pending, revision 4.
- Restarted IDE 40072; actual recovery card showed interrupted/pending tasks. Confirmed reconciliation
  using actual Yes dialog. Prior t1 attempt 153466c122e341d6bde41a204ad7152b retained Interrupted;
  authorized t1 rerun 4ea1bcb1df6b46f9987832874a7a122b succeeded, then dependent t2 execution
  07114f796b974511a7a33f2552b8a142 succeeded once. Findings cite actual files/source lines.
- Final Unverified revision 16, t1 history count 2, t2 history count 1. Normal IDE close and restart as
  process 19068 preserved exact final state/revision/history. No fixture snapshot substituted for /multi.

Actual exact assistant markers verified in persisted conversation (not only UI rendering):
- Agent/normal: PHASE2_IDE_REAL_OK, turn 15196d8b-1239-4d9c-9760-74da7fef13f8.
- Ask: PHASE2_IDE_ASK_OK, turn aa6e3ceb-4e36-45cf-881b-153bb5d12a7c.
- Plan: PHASE2_IDE_PLAN_OK, turn ca5b5054-fd18-477e-a33f-a4cd8f865a26.
- Claude Code: PHASE2_IDE_CLAUDE_OK, turn 18a3f7cf-4bfb-4bce-b8a2-af24ab0e1174.
Evidence: C:/Users/Hatami.Esmaeil/AppData/Local/Temp/opencode/phase2-ide-acceptance/
actual-multi-recovered.json, result.txt, ide-markers.json. Package/install logs retained under
phase2-ide-current-* and phase2-ide-recovery-* in the same opencode temp root.
UIAutomation initially targeted the wrong recovery card (old exhausted record); refusal verified and
correct new workflow then resumed. No assertion weakened. IDE performance notification reported a
10-second extension stall; no root cause established, must remain open rather than hidden by success.

Artifact remediation implemented after installed IDE tests:
- Large results published separately under workflow-id.json.artifacts with immutable GUID references
  and integrity digest; temp file flushed then moved into final name. Partial .tmp not readable as final.
- Metadata carries shortened summary with explicit artifact notice; original evidence/findings retained.
  Dependent execution hydrates full parent output. Recovery/inventory validate referenced artifacts.
- No automatic deletion: uncertain/reference-bearing data cannot be reclaimed inadvertently; explicit
  2048-file refusal bounds artifact count. Automatic safe garbage collection is NOT IMPLEMENTED.
- Checkpoint also now writes .tmp before publishing final .json.
- New tests WorkflowArtifactTests.LargeOutputIsPublishedSeparatelyAndSurvivesFreshStore,
  MissingCorruptAndUnpublishedArtifactsAreRejected, and DurableSchedulerIntegrationTests.
  LargeParentResultIsRehydratedForDependentAndMissingArtifactBlocksRecovery use actual storage.
- All four projects built Debug/Release and both suites passed 1302/1302, zero skipped/failed:
  phase2-ide-artifacts-Debug.trx and phase2-ide-artifacts-Release.trx.
- Final inventory validation/count bound rerun: all eight individual builds succeeded, 1302 passed,
  0 failed, 0 skipped in both configurations; phase2-latest-Debug.trx and phase2-latest-Release.trx.
  Latest artifact
  code is NOT yet installed in IDE. No real forced-kill artifact/checkpoint write test yet: PARTIAL.

Overall NOT COMPLETE: worktree ownership BLOCKED; hang/file replacement root causes unresolved; full
forced-kill matrix and pause/retry UI journeys incomplete; arbitrary store state-rewrite validation and
complete structured audit still incomplete. Actual provider /multi recovery and mode smoke gaps ARE
closed by evidence above; older sections describe historical status only. No commit/push/publication.

## Real provider test outside Visual Studio

At user's direction, actual provider execution tested without interacting with Visual Studio. Repeatable
runner: tools/Test-Phase2Provider.ps1, adapter: tools/Phase2ProviderProbe.cs (manual integration probe,
not part of xunit or production VSIX). Uses installed Release Core client/scheduler/store/recovery and
existing SettingsStore/DPAPI transport configuration. No credentials printed or settings modified.

Actual gateway discovery: deepseek-v4-flash advertises tools; cx/gpt-6.1-sol does not. Probe selects the
advertised tool model. Two real requests per child verify actual tool calling, execute a narrowly scoped
read of README.md:1-30, then require exact PHASE2_PROVIDER_CHILD_OK final marker.

PASS evidence directory:
C:/Users/Hatami.Esmaeil/AppData/Local/Temp/opencode/phase2-provider-eb53f12e70104e099b0119577c62fd9e
- Workflow real-provider-recovery; parent execution 50069bb6c7e04e668b32df0879cf3688.
- After actual parent provider success and completion commit, named event signalled and child process
  forcibly stopped before dependent dispatch. Child had zero history at kill boundary.
- Fresh recovery process authorizes safe resume and executes dependent against actual provider.
  Child execution 39391526ddc147479acbf50eb867982f, exactly one attempt per task.
- Both processes verify exact normal chat PHASE2_NORMAL_CHAT_OK. See normal-chat.txt.
- provider-events.jsonl holds two execution/tool/marker records, each with reported 1122 prompt tokens.
- Final persisted state Unverified, revision 14 (not independently verified; never upgraded to Verified).
- Third fresh PowerShell process loads final state, checks attempt counts, verifies terminal resume is
  rejected. See fresh-reload.txt. Results survive process exit/reload.
- Release full regression after real provider test: 1299 passed, 0 failed, 0 skipped;
  phase2-results/phase2-after-real-provider-Release.trx.

Failures retained, not counted as passes: c1306d6ae1ff45a58e74fc872f2d1b95 and
b5ae60336c8d4c0f80edd3bf9f37ed64 had exact normal marker mismatch (one output malformed),
8fd1de5bc9d64609a8dd3163f26ec9de did not reach completion before bound (running snapshot retained).
Probe uses ConfigureAwait(false) and larger output allowance with explicit formatting system prompt;
no production assertion or model capability check removed. Directory 39dc4236b4594c779994cd8976393b30
completed both actual provider tasks but runner falsely treated uncached Process.ExitCode as failure;
fixed test runner by retaining process handle and refreshing before ExitCode assertion. Final clean run
above passed. No provider reliability guarantee extrapolated from one successful journey.

Scope: real provider + real file read + scheduler + disk + forced kill + fresh-process recovery PASS.
This is NOT real /multi planning, AgentHarness tool-policy/UI, Claude, or IDE recovery acceptance.
Those unexecuted requirements remain as documented below; no fixture-as-/multi claim.

## Continuation after graph refresh

Full codebase-memory index refreshed first: generation 2026-12-21T11:05:30Z, 6452 nodes, 36967 edges.
Exact coverage checked for contracts/scheduler/store/recovery/snapshot; no recorded parse gap on those
paths. Source was also read. Index reflects inspection baseline; subsequent changes need reindexing.

Implemented and verified in this continuation:
- Shared WorkflowTransitions.Move validates scheduler, restored-load, resume, cancellation and explicit
  retry task/workflow mutations. Explicit retry is distinct from ordinary transitions: failed workflow
  and failed/blocked tasks can reopen only on that path after recovery eligibility/budget checks.
- WorkflowTransitions.Finish validates attempt lifecycle. Only Running can finish; completed attempts
  cannot reopen. All enum pairs covered for ordinary/recovery/retry workflow/task and attempt operations.
- Store enforces retained history: existing attempt identities cannot change; completed attempt payloads
  cannot change or disappear, including through direct revision-valid saves. Regression uses real store.
- Persisted non-secret metadata records workflow/task/execution, parents, role, checkpoint reference,
  backend/model/mode before executor starts. Read-only coordinator supplies resolved model per task.
  Metadata is immutable after attempt creation. Older records default to empty metadata, preserving reads.
- Recheck cancellation inside the attempt-commit lock to avoid starting a new attempt after a committed
  cancellation during backoff/dispatch races.

Files: WorkflowContracts.cs, WorkflowScheduler.cs, WorkflowRecovery.cs, WorkflowStore.cs,
WorkflowSnapshot.cs, WorkflowAttempt.cs, new WorkflowExecutionMetadata.cs, MultiAgentCoordinator.cs,
new WorkflowTransitionValidationTests.cs, DurableSchedulerIntegrationTests.cs.

New exact regression tests:
- WorkflowTransitionValidationTests.EveryWorkflowPairIsValidatedForSchedulerResumeAndExplicitRetry
- WorkflowTransitionValidationTests.EveryTaskPairIsValidatedAndForeignTasksCannotBeRewritten
- WorkflowTransitionValidationTests.EveryAttemptPairRejectsReopeningAndPreservesRejectedLifecycle
- DurableSchedulerIntegrationTests.StoreRejectsRewritingOrRemovingCompletedAttemptHistory
- DurableSchedulerIntegrationTests.AdapterMetadataAndCorrelationAreDurableBeforeInvocation

Latest complete runs supersede counts below: **1299 passed / 0 failed / 0 skipped each** in Debug and
Release; all four projects built individually in both configurations (8 successful builds).
TRX under the retained evidence directory: `phase2-transition-integrity-Debug.trx` and
`phase2-transition-integrity-Release.trx`. No timeouts inflated, tests skipped or assertions weakened.

Remaining acceptance status:
- Centralized service/scheduler/attempt transition operations: PASS for enumerated paths and tests;
  arbitrary direct state writes through public snapshot/store remain outside transition authorization.
- Durable non-secret metadata: PARTIAL (provider-specific identity and comprehensive structured audit
  stream still not complete). Backward-compatible defaults are deliberate, not fabricated metadata.
- Artifacts: NOT IMPLEMENTED; inline bounded results remain. No artifact crash test claimed.
- New package inventory UI/startup: PARTIAL; not installed/retested in IDE in this continuation.
- Real provider /multi crash-resume success, all-mode LiteLLM/Claude IDE regressions: NOT IMPLEMENTED as
  verified journeys in this continuation. No fabricated provider executions or fixture-as-E2E claims.
- Worktree ownership: BLOCKED as above. No uncertain worktree touched.
- Hang investigation: retained shell test reviewed; it uses port release/rebind and 60-second readiness
  wait, but that is not proof of root cause. No debugger found by targeted installed-tool search; dump
  stack analysis remains undone. BLOCKED/unresolved, no speculative production shell fix.

Observed unrelated IDE process 26200 with unsaved Carousel document; left untouched. No VSIX installation,
provider settings modification, commit, push or release. **PHASE 2: NOT COMPLETE**.

## Verified Phase A changes in this run

- Added post-durable-completion notification to the existing scheduler. Process termination test waits at
  this exact boundary, before dependency eligibility is evaluated. No separate outbox is necessary: whole
  snapshot contains completed parent and unstarted dependent; under exclusive execution ownership a fresh
  process derives eligibility from this committed state. Parent/child each retain one attempt.
- Checkpoint written by scheduler now carries the next committed revision, not the previous revision.
  Recovery validates revision correspondence, retaining compatibility with older preceding-revision records.
- Package background-load inventory covers every conversation directory and every primary JSON file
  without the previous Take(MaxFiles+1) truncation. Per-record corruption is isolated. Other conversations
  are exposed read-only in the recovery UI. Actual package startup/IDE visibility is NOT VERIFIED this run.
- Retry intent persists failed execution ID and UTC eligibility before delay. Recovered scheduler waits
  until the recorded time. Failed attempt is retained byte-for-byte; next attempt receives a distinct ID.
  Cancellation during delay leaves a durable cancelled workflow without another invocation.

Exact tests executed:
- WorkflowProcessCrashTests.TerminatedProcessReleasesLeaseButNeverAutoResumesItsRunningTask(true,true,false):
  forced kill after parent commit, fresh process recovery, exactly one dependent attempt, no repeated parent.
- Same theory (false,false,true): forced kill during retry intent/backoff; fresh process honors due time,
  exactly one retry, immutable previous result, completed workflow cannot resume again.
- Existing adjacent running-task crash cases retained and passed.
- WorkflowInventoryTests.AllConversationsAndStatesAreInventoriedWithoutMutationOrExecution: all enum states,
  cancellation intent and corrupt conversation; repeated read-only scans leave on-disk bytes unchanged.
- DurableSchedulerIntegrationTests.CancellationDuringPersistedBackoffPreventsNextAttempt: persisted intent,
  cancellation token handling, no retry invocation, fresh load cancelled.

Actual last full runs: **1294 passed, 0 failed, 0 skipped in both Debug and Release**. Eight individual project
builds passed. Evidence directory: C:/Users/Hatami.Esmaeil/AppData/Local/Temp/opencode/phase2-results/
`phase2-p0-final-Debug.trx`, `phase2-p0-final-Release.trx`. First targeted run: 9/9 passed in
`phase2-p0-boundary.trx`. A compile variable-shadowing error and missing SDK namespace were corrected;
inventory fixture initially lacked verifier evidence and failed, then was corrected without weakening
production validation. Prior failed TRX retained.

Final acceptance matrix for this run:

| Requirement | Status | Evidence / remaining work |
|---|---|---|
| Completion before dependent scheduling | PASS | exact boundary kill + fresh process + CAS/lease tests |
| Concurrent scheduler ownership | PASS | existing actual OS lease tests and process death releases lease |
| All-conversation inventory Core | PASS | actual store, all states, repeated immutable scans |
| Package startup and cross-conversation UI | PARTIAL | implementation builds, no new IDE validation |
| Durable retry/backoff | PASS for tested boundaries | actual process kill/due-time/history and cancellation tests |
| Real provider-backed /multi recovery | NOT IMPLEMENTED as verified journey | prior provider capability failure; no successful journey in this run |
| Full centralized recovery state machine | NOT IMPLEMENTED | guarded direct rewrites remain |
| Full execution metadata / artifact management | NOT IMPLEMENTED | snapshots still contain bounded result bodies |
| Worktree ownership/recovery | BLOCKED | missing Phase 1 repository/base/branch ownership lifecycle |
| Hang / replacement root cause | BLOCKED | dump (382488270 bytes) and sequence confirmed retained; no stack analysis/root cause established |
| Full IDE regression | NOT IMPLEMENTED this run | previous actual IDE evidence remains historical only |

No Visual Studio process was closed this run. An unrelated open Carousel IDE was observed and left alone.
No VSIX packaged/installed this run. No provider settings modified. No commit/push/publication.
P0 Core progress is verified, but P0 IDE/provider and P1 gaps remain. **PHASE 2: NOT COMPLETE**.

## Inspection and plan

Inspected current WorkflowScheduler, WorkflowStore, WorkflowSnapshot/Attempt/Checkpoint, WorkflowRecovery,
workflow contracts, coordinator, chat recovery partial, package startup, process-crash tests and the prior
actual-verification/test matrix. Existing whole-snapshot CAS and process-owned file leases are reused.

Initial gaps and root causes:
- Completion already saves before dependent eligibility; exact crash window was untested. Add an observable
  committed-boundary notification and deterministic child-process kill, then resume in a fresh process.
- Checkpoint payload uses the preceding revision; pair next-revision checkpoint with committed snapshot.
- Discovery is conversation-local, truncated by Take(MaxFiles+1), not package-owned. Inventory all on-disk
  conversations, isolate errors per record, expose cross-conversation inventory without automatic execution.
- Retry is immediate; no persisted due time or restart protocol. Add durable retry intent before waiting,
  use it as recovery authority only with a committed failure and bounded remaining attempts.
- Recovery rewrites bypass transitions; metadata/artifacts incomplete. Later phase, after P0 evidence.
- IDE provider journey previously failed tool capability validation. Do not remove that check; inspect model
  metadata/configuration and run actual /multi when Phase A passes.
- Worktree ownership absent; remains BLOCKED, no directory/repository manipulation is authorized here.
- Retained hang dump/sequence require investigation, not timeout inflation or speculative shell changes.

Order: exact durable boundary and tests/build; global startup discovery and tests/build; durable retry and
process tests/build. Stop on unresolved P0 failure before provider/state/artifact/IDE regression phases.
No commit, push, publication, new persistence backend or changes to read-only delegated permissions.
