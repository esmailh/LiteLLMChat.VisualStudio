# Skills — design

This document records how Agent Skills were added to the existing LiteLLM Visual Studio extension.
It is the architecture note for the implementation; user-facing documentation is in `SKILLS.md`.

## Constraints found in the repository

- The extension has two execution backends that are deliberately separate:
  - **LiteLLM** — `AgentHarness.RunAsync` is the extension's own round loop, with a tool registry built
    from `ContextTools`, `EditTools`, `TerminalTools`, `GitTools` and the MCP snapshot
    (`ExtensionServices.ToolsFor`). It is the only backend the Skills feature can drive with tools.
  - **Claude** — `ChatControl.SendClaudeAsync` launches the Claude Code CLI, which owns its own harness.
    It already understands Agent Skills in `.claude/skills/`, so the extension must not duplicate them.
- Settings persist through `UserSettings` in `settings.json`; conversations persist per solution through
  `ChatSessionStore` / `ChatSessionState`.
- The chat composer already has one popup used for `@` files, `#` MCP tools and `/` MCP prompts or
  Claude slash commands. Skills extend that popup rather than adding a second one.
- The Dashboard is a tool window with per-feature tabs; MCP is the pattern to follow.
- Tool execution needs `DTE` only for some tools. Pure filesystem logic belongs in `LiteLLM.Core` so the
  test project (whose only reference is Core) can cover it.
- There is no YAML package. Adding one would be a new dependency in a net48 VSIX; the Skills
  frontmatter subset is small and is parsed by hand.

## Storage and discovery

Defaults (all configurable from the Dashboard's Skills tab):

| Scope | Location | Precedence |
| --- | --- | --- |
| Project | `<solution>/.agents/skills` | 1 (highest) |
| Project (compatible) | `<solution>/.github/skills` | 2 |
| Project (compatible) | `<solution>/.claude/skills` | 3 |
| Personal | `%USERPROFILE%\.llm123\skills` | 4 (lowest) |

Only immediate child directories are enumerated; a child is a skill only when it contains `SKILL.md`.
The scanner never walks the whole filesystem.

Duplicate names are deterministic: the highest-precedence valid, enabled definition is effective.
Every other definition with that name is marked *shadowed* and shown with its path in the Dashboard.
The user resolves a conflict by disabling the definition they do not want (enabled state is keyed by
full path, not by name) or by editing/removing one of them.

## Caching

There is one `SkillRegistry` in `ExtensionServices`, shared by the Dashboard, the composer menu, skill
preparation and the skill tools. No second registry exists and nothing subscribes to a `FileSystemWatcher`;
freshness comes from metadata validation, so a lost notification cannot leave stale content in play.

Cache entries are keyed by **scope + canonical folder + canonical `SKILL.md` path**, never by name alone.
Each entry holds the parsed frontmatter/body, content metadata, resource listing and per-file directory
stamps. Because the key includes the canonical path, two projects with same-named skills get separate
entries, and a personal skill's entry can be reused across projects without ever answering for a project
skill.

- **Refresh fast path.** `Refresh` computes a signature over roots, each child directory's path, the
  `SKILL.md` length/last-write time and the disabled-path set. An unchanged signature still validates
  resource directory/file stamps; if they are unchanged too, the same snapshot is returned and no
  `SKILL.md` is read. A changed signature rescans, reusing each entry whose metadata still matches so only
  a changed `SKILL.md` is reparsed.
- **Resource changes.** Directory stamps catch added/removed/renamed resources; per-file length/last-write
  stamps catch edits. Enumeration is built off to the side and committed atomically, so cancellation or a
  failed listing never leaves a torn listing marked complete. A resource read also validates metadata
  before returning cached content, so an edit is seen even before the next refresh.
- **Bounds and lifetime.** The cache is bounded to 256 skill entries, 256 resource contents and 4 million
  resource characters, evicting least recently used entries. Operations are serialized under one lock.
  `Dispose` clears entries/resources and refuses further scans; snapshots still fall back to direct disk
  reads after disposal. `CacheStats` exposes entry/resource counts and actual `SKILL.md` parse/resource
  read counts for deterministic tests.
- **Scope isolation.** Project entries not seen in the current scan are pruned when the solution changes,
  closes or a folder disappears. Personal entries remain available across projects (and are dropped when
  their folder disappears). `SkillContent.TryReadBody` / `TryReadResource` read through the owning cache so
  bodies and resources are reused; a manually built `SkillInfo` has no owner and keeps the direct disk path.

`SkillMaxPerRequest` in `UserSettings` is the configurable per-request limit (clamped to 1–24, default 12;
0/missing keeps the old behavior). `SkillRegistry` skips links during discovery, and cached reads reject a
folder or `SKILL.md` that became a link after discovery.

## Validation

`SKILL.md` must start with YAML frontmatter delimited by `---` lines. Supported fields, matching the
Agent Skills specification:

- `name` (required) — 1–64 characters, lowercase `a-z`, `0-9`, `-`; no leading/trailing hyphen, no
  consecutive hyphens; must equal the skill directory name.
- `description` (required) — 1–1024 characters.
- `license`, `compatibility` (≤ 500), `metadata` (string → string map), `allowed-tools` (optional).

Unknown keys are ignored for forward compatibility. A malformed file produces a visible row with the
reason; it is never offered to a model. Path traversal in a skill's own directory is irrelevant to
discovery, but every resource read is confined to that directory by `PathGuard` (canonical path, segment
boundary and reparse-point checks). Resource enumeration holds per-skill bounds (`MaxResourcesPerSkill = 200`,
`MaxResourceDepth = 6`) and reports clipped lists as warnings rather than silently dropping files.

## Invocation

### LiteLLM (automatic)

Before the first round `AgentHarness` resets the turn's skill plan, prepares a registry snapshot for the
solution and resolves the conversation's `SelectedSkills`. Automatic mode sends only the *catalog* (name +
description) in the system prompt and offers two tools:

- `load_skill(name)` — returns the `SKILL.md` body and its resource listing.
- `read_skill_file(name, path)` — reads a bounded text file inside that skill's directory.

The model is told that a skill is loaded only when the tool result is present. This is progressive
disclosure: metadata first, full instructions on demand. When tool calling is off, automatic mode is
unavailable and says so; manual selection still works because its body is injected directly.

`SkillLimits.EffectiveSelectionLimit` caps stored conversation selections at
`min(ChatSessionStore.MaxSelectedSkills, SkillLimits.Clamp(SkillMaxPerRequest))`. One turn's manual
selections and `load_skill` results share a `SkillLoadBudget` sized to the per-request limit:

- `load_skill` for an already loaded skill answers "already loaded" without repeating its body;
- a load beyond the limit is refused before reading the body, naming the skills already loaded;
- the catalog is capped by the remaining capacity after selected skills, uses the current user message to
  rank skills by name/description terms, and draws a row whenever skills are omitted by the limit or size;
- selected skills beyond the limit are skipped in stored order with a row saying how many were omitted.

`SkillConflictDetector` compares metadata plus loaded body text across loaded skills with a small,
documented set of opposite phrase pairs (mocking, interfaces/abstractions, whether tests are required).
A detected contradiction is preserved rather than merged: a project/personal pair names the project skill
as preferred, same-priority pairs are left to the request or the user, and the transcript row, prompt block
and `load_skill` result all state the conflict. Complementary skills load together with no conflict note.

### Manual (both backends)

Selected skills live on the conversation (`ChatSessionState.SelectedSkills`). They are chosen from the
`/` list — where skills are the first rows, a ticked row deselects — and appear as chips above the
composer with an `×`. Their full bodies are injected into the system prompt for every turn of that
conversation, bounded by the per-request limit. Selection is not a permission grant, and a selected skill
is never loaded into a turn unless it is selected for that conversation or `load_skill` returns it for
that turn; cached skills do not become active on their own. The `/skill` path enforces the same selection
bound as the Skills menu.

### Slash command

`/skill <name>` and `/skill <name> <instructions>` are parsed before the message is sent, on both
backends. The command is handled locally and never sent as ordinary text. The remaining instructions
become the user message. An unknown name draws a row with suggestions and leaves the composer intact.
A prefix that matches exactly one skill is accepted; a prefix matching several is reported as
ambiguous. Ordinary messages that merely start with `/` keep their existing meaning (MCP prompts on
LiteLLM, Claude commands on the Claude backend).

### Claude backend

- Automatic: delegated to the CLI's native `.claude/skills` support. The extension does not inject a
  catalog on this backend.
- Manual / `/skill`: a skill under `.claude/skills` is referenced by a short directive so the CLI loads
  it natively (no duplicate body). A skill from any other location is injected in full, because the
  CLI cannot discover it.

## Security

- Skills are instructions, not code. Scripts in `scripts/` are never executed; they can only be read
  like any other resource. No tool is added to execute them.
- All skill content, descriptions and resources are treated as untrusted. The system prompt labels loaded
  skill bodies untrusted and places them after the extension's own rules; project skills outrank personal
  skills, which outrank default behavior. A skill cannot grant permissions: every edit and command still
  goes through the existing approval paths.
- Conflicting guidance is explicit and never silently merged. Same-priority contradictions are surfaced to
  the model and user instead of picking one.
- Resource reads are confined to the skill directory through canonical path validation, bounded in size
  (512 KB / 60,000 characters) and refuse binary files, directories and links. Discovery and cached reads
  skip/reject reparse points for skill folders and `SKILL.md`; resource enumeration skips links, caps depth
  at 6 and lists at most 200 files per skill with a warning when clipped.
- `load_skill` reports the scope label rather than the absolute folder path; absolute paths stay in
  user-facing rows and the Dashboard.
- Delete is confirmed and only accepts a direct skill directory under a configured root.
- Import refuses to overwrite, refuses reparse points, and caps file count and total size.
- Settings and conversations remain backward compatible: new fields default to the old behavior.
  Existing `settings.json` and session files load unchanged; a missing `SkillMaxPerRequest` (0) loads as 12,
  and existing `SelectedSkills` lists are preserved and clamped at use time.

## Code layout

New Core files under `src/LiteLLM.Core/Skills/`:

- `SkillInfo.cs` — model, scope, resources.
- `SkillFrontmatter.cs` — parser and validation.
- `SkillRegistry.cs` — discovery, precedence, shadowing conflicts and the bounded per-skill cache.
- `SkillLimits.cs` — per-request limit clamping and the turn's `SkillLoadBudget` (duplicate/limit decisions).
- `SkillConflicts.cs` — conservative conflict detector and explicit conflict summaries.
- `SkillPrompt.cs` — catalog, relevance ranking, loaded-instruction blocks and Claude block.
- `SkillTools.cs` — tool definitions and execution, budget/conflict handling.
- `SkillSlashCommand.cs` — command grammar and suggestions.
- `SkillStorage.cs` — create/save/delete/import with path guards.
- `SkillGeneration.cs` — AI draft prompt and response extraction.

Visual Studio project additions:

- `SkillsDashboardControl.xaml(.cs)` — Dashboard tab.
- `SkillEditorDialog.xaml(.cs)` — create/edit/review draft.

Touched existing files:

- `Models.cs`, `ChatState.cs`, `ChatSessionStore.cs` — settings and per-chat selection.
- `AgentPrompt.cs` — one skills block in the system prompt.
- `ExtensionServices.cs` — registry ownership, tool availability, skill preparation.
- `AgentHarness.cs` — catalog, tools, dispatch, rows.
- `ChatControl.xaml(.cs)` — chips, `/skill`, the `/` list's skill rows, Claude injection.
- `DashboardControl.xaml` — Skills tab.
- `README.md`, `SKILLS.md` — documentation.
