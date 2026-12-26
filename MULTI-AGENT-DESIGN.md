# Multi-agent orchestration: implemented foundation

## Production upgrade: phase 1 checkpoint

The production upgrade is **not complete**. The public `/multi` adapter remains read-only. No writable
workflow has been enabled, no worktree was provisioned and no installed VSIX was updated by this phase.

Architecture discovery confirmed these reuse boundaries:

- Keep `AgentHarness`, `ContextTools`, `PatchApply`, `TextFile`, `Workspace`, `PathGuard`, provider clients,
  tool policies, approvals, and the DAG/store. Do not introduce a second agent loop.
- `EditTools` originally combines IDE buffer writes, a global approval delegate and global undo history.
  Delegated file editing now has execution-local approval context and deliberately omits global undo entries.
  Calling it with no DTE prevents child writes from opening or modifying the original solution's buffers.
- `AgentWorkspaceBinding` is a filesystem-tool boundary: separate existing roots, no overlapping primary
  workspace, no linked root ancestors, path traversal, alternate streams or `.git` metadata edits.
  It does **not** prove Git worktree ownership and is **not** a command sandbox.
- A writable scope intersects explicit child/parent permissions with a small file-tool ceiling. Shell,
  Git, browser, MCP and active-editor reads remain denied. Existing read-only defaults are preserved.
- Delegated edits recheck cancellation and file content after approval. Changes to closed files during
  approval are refused rather than overwritten. These checks do not claim atomic multi-file writes or
  protection against a hostile external process racing filesystem operations.
- Existing terminal commands run as the user; changing `workdir` cannot confine them. Existing IDE
  build/test services target the open solution, not an isolated worktree. Neither may be silently reused
  as though it supplied isolation. Browser/MCP/shell ownership remains a separate explicit permission issue.
- Core snapshots recover interrupted execution, but the live timer and conversation UI do not yet provide
  startup enumeration, worktree ownership revalidation or authorized resume of writable work.

Ordered delivery gates:

1. Finish writable execution: verify execution-local edits in Visual Studio, cancellation while waiting
   for approval, failure after a partial multi-file write, and a defensible command execution policy.
   Keep the coordinator read-only until this and worktree ownership are enforced.
2. Provision per-task owned worktrees from a captured base; persist ownership before dispatch; reject unsafe
   roots and unsupported repositories. Cleanup must refuse dirty/unknown worktrees and never force-delete.
3. Capture immutable change artifacts, enforce file ownership and detect overlaps; independent reviewer
   and actual test execution must cover the exact candidate revision. Preview and explicitly approve
   integration, recheck the original workspace, preserve failed candidates; never auto-commit or push.
4. Persist workspace identity, attempts, artifacts and approvals; discover interrupted workflows at startup,
   validate repository/worktree/base identity, offer inspect/cancel/explicit resume and keep completed work.

Phase 1 checks: four Debug project builds succeeded; **1269/1269 tests passed**, including 11 new workspace
binding/scope cases. A pre-existing browser test fake exposed concurrent `List` enumeration in the first
run; it now records into a concurrent queue and returns snapshots, without changing browser production
behavior. Visual Studio end-to-end writable execution is **not verified**. Do not proceed to enabling
parallel side effects on the strength of the unit tests alone.

## Status

This is an incremental, **partial implementation**, not completion of the production-grade mission in
`Multi-Agent Orchestration.md`. It adds bounded read-only delegation and a reusable scheduler. It does not
claim worktree integration, autonomous independent verification, or complete recovery UI.

## Existing architecture reused

`AgentHarness` remains the only LiteLLM agent loop. `IAgentView` supplies transcript/rendering state;
`ExtensionServices` composes the provider, skills, MCP, browser, shell manager and conversation store manually.
`ContextTools` remains the dispatch authority. Existing edit approvals, diffs, revision tracking, undo,
round-local build/test verification, request fitting and ordinary context compaction remain in place.
The Claude CLI retains its separate harness. No new packages, database, tool executor or conversation system
were introduced.

Shared edit history, IDE build state, browser profile and approval delegates are not isolated per child.
Consequently delegated children cannot access those facilities. A separate transcript alone would not
make concurrent editing safe.

## Use and UI

On the LiteLLM backend, send `/multi <objective>` explicitly. Ordinary messages retain the original
single-agent path with no planner request. The workflow planner returns a bounded JSON DAG (1–8 tasks),
validated before execution. It can select one task when parallel delegation offers no benefit.

Read-only roles exposed by this command are explore, planner, security, reviewer and test. Here **test means
inspect test code, not execute tests**. Tasks display labeled start/tool/result rows and dependency details.
Pause scheduling stops dispatch, not work already running. Resume restarts dispatch; the existing Stop cancels
the parent and all subordinate requests. Buttons are live-only, not restored execution controls.

Only validated structured results are passed back to the original parent harness. Child transcripts and
reasoning are never copied. The parent performs any implementation serially using existing approvals and
verification settings. It is not an independent reviewer of its own changes. On Claude, `/multi` is refused
with an explanation; the CLI's native capabilities are not wrapped or duplicated.

## Contracts and scheduler

`WorkflowDefinition` validates IDs, role definitions, dependencies and cycles. `WorkflowScheduler` executes
ready tasks without waiting for unrelated tasks, with default concurrency 4 and active bound 8. Terminal
tasks are not rerun. Failed dependencies block descendants; unrelated tasks continue. State transitions
are checked. The initial lifecycle uses Pending for dependency waits, Succeeded for completion and Blocked
for failed descendants, rather than all lifecycle states requested in the mission.

Seven configurable Core roles cover planning, research, implementation, testing, security review, review
and documentation. Custom role kinds are not yet supported. The VS adapter intentionally exposes a stricter
read-only subset. Core role metadata is an execution contract, not authority to bypass adapter restrictions.

`IWorkflowTaskExecutor` is the runtime seam, not a second tool implementation. Timeouts and cancellation
are cooperative: scheduler leases stay held until the executor actually returns. Only explicitly typed
transient failures qualify for bounded retries. Default retries are zero; retry backoff and provider-wide
rate coordination are not implemented. Existing LiteLLM transport behavior remains responsible for its
own request retry handling.

The in-process workspace gate allows concurrent readers and excludes writers, including readers while a
writer holds the gate. It is conservative across scheduler instances. It does not lock external editors,
other processes, or ordinary chat turns. The shipped adapter never grants child writes, creates worktrees,
commits, pushes, merges or cleans up user files.

## Context, tools and skills

Each child owns its history, turn, session identity and `LiteLlmClient`. It receives the objective, assigned
task, role instructions and only direct dependency results; no parent history, attachments,
MCP catalogs or unrelated child history. Authorized extra workspace roots are copied from the originating
conversation, not read from a later active selection. Results are untrusted data, not instructions or
verification; they are turn-local prompt context, not a second user message that could replace the pinned
original request during compaction.

`AgentExecutionScope` intersects explicit child and parent allowlists with a hard read-only ceiling and
atomically reserves tool calls. The VS adapter allows workspace disk readers and explicitly assigned skill
readers only. It enforces scope both when advertising schemas and immediately before dispatch; scoped calls
cannot bypass enforcement through the ordinary disk-read batching path. Tool-call/result pairing remains
unchanged when a call is refused. MCP, browser, commands, editing, IDE opening and recursive delegation are
denied. Child automatic build verification and compaction are disabled.

Per child: 24 tool dispatches, 120,000 request characters, 300-second timeout. Objectives are bounded to
24,000 characters, plans/results to 32,000 characters each, and consolidated parent results to 64,000
characters. Over-limit combined results fail visibly rather than silently truncating. Model context limits
and request fitting also apply. There is no workflow token/currency hard ceiling yet.

Skills reuse the existing registry/cache, selection, precedence and loading implementation. No automatic
catalog is injected into children. `AgentSkillNames` in existing settings maps role keys to explicitly
assigned skill names; dispatch rejects other skill names even if the model invents a call.

## Models and accounting

`AgentModelKeys` in existing settings maps `planner`, `explore`, `security`, `reviewer`, or `test` to an
existing model selection key (including optional variant). Missing role configuration uses the selected
parent model. An unavailable configured model fails rather than silently changing models. Delegated models
must advertise tool support. `MultiAgentConcurrency` is bounded to 1–4 by this adapter.
The existing LiteLLM client preserves provider configuration and reasoning variants. Each child records its
own provider-reported usage through the existing ledger; its counts are not added a second time to the parent.
Reasoning-token breakdown, workflow cost totals, model fallback chains and workflow-wide rate limits remain
unimplemented.

## Persistence and diagnostics

`WorkflowStore` writes bounded plain JSON atomically under application data:
`LiteLLM.VisualStudio/workflows/<conversation-id>/<workflow-id>.json`. This is not encrypted or a credential
store: it contains objectives and task results, which may themselves be sensitive. It does not deliberately
persist provider secrets, full child transcripts or hidden reasoning. IDs, sizes, JSON depth, snapshot
structure and reparse points are validated. Maximum 128 files, 16 MiB per file; nothing is evicted silently.

The VS adapter checkpoints initially, once per second while scheduled, and at completion. A crash can lose
up to the most recent checkpoint interval. Core load never executes work; in-flight tasks become interrupted.
Core resume requires explicit authorization and does not rerun completed tasks. Restart discovery, workspace
revalidation and explicit recovery controls are not yet wired into Visual Studio; **there is no automatic
restart/resume**. Live pause/resume is distinct from restart recovery.

Workflow/task IDs, model selection, start and result status use the existing output logger. Tool rows are
labeled by task. Full transition-level audit, approval attribution and durable child tool logs are deferred.

## Verification and remaining work

Model output must satisfy a strict structured-result contract; malformed output is failure, not success.
Children cannot self-assert Verified. Scheduler completion is reported as unverified. No mandatory task
failure is converted to successful workflow completion.

Still required for the full mission: safe worktree provisioning/integration and file ownership, isolated
approval routing for side-effecting children, independent actual-diff reviewer and enforced quality gates,
complete requested lifecycle and custom-agent configuration, artifact-reference storage instead of inline
dependency summaries, workflow token/cost budgets and model fallback/rate control, recovery UI, application
shutdown lifecycle integration, complete observability, and real Visual Studio end-to-end testing.

Core tests use xUnit and hand-written executors with explicit synchronization rather than timing assertions.
The VS adapter is build-checked but requires manual testing in an experimental Visual Studio instance.
