# LiteLLM Chat for Visual Studio

Bring an OpenAI-compatible AI assistant — or your Claude Code CLI — into Visual Studio without leaving the IDE. LiteLLM Chat connects to one or more LiteLLM gateways, lets you choose the model that fits the task, and provides a focused chat experience for understanding, planning, and changing code. It is also an MCP client, so the assistant can use the tools, resources and prompts of the servers you already run.

> **Bring your own model and endpoint.** This extension does not include an AI model or hosted service. You provide the LiteLLM/OpenAI-compatible endpoint and credentials, or the Claude Code CLI installed and signed in under your own account.

## Highlights

- **Two execution backends**: the built-in LiteLLM agent loop, or the Claude Code CLI for turns that should run in Claude's own harness.
- **Ask, Agent, and Plan modes** inspired by modern coding assistants.
- **Multiple LiteLLM gateways** with independent enable/disable controls.
- **Model discovery and live search** from configured `/v1/models` endpoints, with a picker that filters by model name, id and connection name as you type and shows the connection name in each model's label and tooltip.
- **MCP servers** over stdio, Streamable HTTP, and legacy HTTP+SSE: tools, resources, prompts, per-call approval, a browser, and a live log.
- **Streaming responses** with optional reasoning display and a responsive UI: request preparation and sizing run off the UI thread, session saves are coalesced in the background, activity updates are throttled, and final markdown and conversation replay are rendered in short background slices.
- **Markdown rendering**, fenced code blocks, inline code, and Copy Code.
- **Clickable file and method links**: paths in a reply open in the editor, and C# types and members named in a reply jump to their declaration.
- **Solution-aware context**: active file, selected text, files, folders, and Problems from the Error List.
- **`@` file mentions** that search the solution — and any project folder added to the conversation — as you type and attach the file you pick; connected MCP resources appear in the same list.
- **`#` tool mentions** that pick which MCP tools a turn may use, and `/` for `/compact`, the connected servers' prompts (or Claude's own commands on the Claude backend).
- **Workspace tools** for reading, searching, listing, opening, and editing solution files.
- **A browser the agent drives, with the session it signed in to**: `browser` opens a real Chrome or Edge window on a profile of its own — a Grafana sign-in, a consent screen, a key shown once — and stays signed in between messages. A login form's username and password are remembered locally with Windows DPAPI per exact origin and filled next time; the credentials never enter the chat, transcript, log or tool result. It can read the page, click the link or button by its text, fill a field, and run JavaScript in the page, so the site's own API can be called with the session's cookies while the password never enters the chat. Every action is named on a card first.
- **Project folders per conversation**: work in another checkout, or a shared library, beside the solution — its files are addressed as `Folder/src/Foo.cs` and the choice is saved with the chat.
- **Safe editing workflow** with optional confirmation, visible diffs, Undo, and Visual Studio integration.
- **Automatic build verification** after edits, with errors handed back to the assistant to fix — for any project type — and an optional test run once the build passes.
- **Conversation history** with multiple sessions, rename-from-first-prompt, delete, delete all, retry, cancellation, and a per-conversation switch to send only the current turn.
- **Conversation import and export**: the chat header exports the current chat or all non-empty chats to a plain-text JSON file, imports them back with validation and merge-by-id, and deletes all chats for the solution after confirmation — with no Dashboard Sessions page or Git sync backend.
- **Per-model token usage** counted from what each server reported, shown in the Dashboard.
- **Right-to-left chat rendering**, including mixed Persian/Arabic and English text.
- **Modern Dashboard** for Connections, MCP and Skills: rounded cards and hero headers, pill tabs, searchable rows with tags, split-pane MCP details, a collapsible Skills locations expander and a status bar, with all existing actions preserved.
- **Visual Studio theme integration** for light, dark, and high-contrast environments, using shell text and border brushes so Dashboard icons, selected tabs and list cards remain visible in custom dark themes.
- **Local diagnostics** through the LiteLLM Output window and status bar.
- **Full GitLab CLI access** with command confirmation, host detection and separately approved browser sign-in when needed, including Claude's packaged Git/GitLab wrapper.
- **Optional RTK output compression** for supported Git commands on LiteLLM, retaining real command status and bounded raw details.
- **Model-aware compaction** that accounts for instructions, attachments and selected MCP tool schemas before allocating history space, with no fixed character ceiling and provider overflow handled by folding and retrying the round.
- **opencode-style tool rounds**: no fixed step budget by default; an optional positive wrap-up limit asks the model to summarize without tools instead of pausing on a Continue/Stop card.
- **Automatic output budget**: **Maximum tokens** defaults to `0`, which uses the selected model's reported output limit (fallback 32000) so reasoning models are not cut off at a fixed 8192 tokens; a positive value still overrides it for every model.
- **Readable compaction**: a **Compacted** row opens to show what the checkpoint replaced, the structured checkpoint the model was given instead, and that the chat keeps every message; `/compact` writes one on demand.
- **Agent Skills** with Dashboard management, manual selection and optional model-directed loading on LiteLLM, importing from either a skill folder or a single `SKILL.md` file.
- **Model variants and request overlays**: choose a named variant per conversation from the composer (`default` clears it), define OpenCode-style provider/model/variant settings, headers and bodies per server, and let reasoning-effort variants appear automatically.

This guide describes **1.8.27**. The installer is **LiteLLM.VisualStudio.vsix**, with versioning inside the project/manifest. Features are not a claim of live validation against every provider, OAuth host or IDE project system.

## Current release — 1.8.27 (2026-12-27)

Version **1.8.27** makes duplicate model IDs from different connections distinguishable in the chat picker by appending the connection name to each model label and shows it in the tooltip, adds live case-insensitive search over model name, id and connection name with multiple-term matching, and switches the Stop button glyph to the standard stop square. It also follows opencode's agent loop for tool rounds, context size and output budgets: there is no fixed per-turn tool-round budget by default (the turn continues until the model answers without a tool call), a positive optional limit asks the model to wrap up without tools instead of showing a Continue/Stop card, the fixed 300000-character request ceiling is gone — the model's own window, automatic compaction, and provider-overflow fold-and-retry decide how large a request may be — and **Maximum tokens** defaults to `0` (automatic): the request uses the selected model's reported output limit (`limit.output` / `max_output_tokens`) with a 32000-token fallback for unknown models, instead of a fixed 8192-token budget that reasoning could exhaust before writing an answer. A positive value still overrides it for every model.

Version **1.8.27** also targets the main causes of Visual Studio freezes during long conversations and replies. Request fitting, sizing and serialization run off the UI thread, conversation saves are coalesced into a background writer with ordered flushes, and the live document is snapshotted instead of normalized in place. Stored turns keep up to 1000 messages as a runaway guard, and trimming a very long turn preserves its leading user request; session-change notifications and session replay are coalesced and run at background priority, cancelling stale replays when the conversation changes. Streaming previews update on a timer with throttled activity rows and no duplicate refreshes, edit diffs build lazily, the inline Plan panel builds content only while expanded, and the final markdown of a streamed reply and history replay are rendered in short dispatcher slices so the window stays responsive while every message is still shown in full.

The Dashboard has been redesigned across Connections, MCP and Skills with rounded hero headers and cards, pill tabs, searchable rows with tags, split-pane MCP details, a collapsible Skills locations expander and a status bar; shared buttons, combo boxes, list rows and tabs also use modern rounded Visual Studio-themed controls. Dark and custom themes use shell text and border brushes so icons, selected tabs and list cards remain visible, and the selected tab's pill border is complete on all four sides. Connection rows show how many servers are enabled and enable Edit, Test and Remove only when a server is selected. **Dashboard > Skills > Import** is now a menu with **From skill file… (SKILL.md)** and **From skill folder…**: a file import validates the frontmatter, creates a folder named for the skill and copies only that file as `SKILL.md`, refusing symlinks, invalid or oversized files, and applying the same overwrite confirmation and atomic replace rules as folder import.

## Previously — 1.8.26 (2026-12-19)

Version **1.8.26** modernizes the Chat header into a compact brand row and a single quiet toolbar with native Visual Studio theme tokens: the session picker is a rounded, glyph-led drop-down, and the prompt list, New chat, Delete, Project and **⋯** menu share one row (dropping under the brand in narrow panes). The **⋯** menu holds **Export**, **Import** and **Delete all**. **Export** writes the current conversation or every non-empty conversation for this solution to a plain-text JSON file; **Import** reads that file back, normalizes every conversation as untrusted input, merges by id keeping the newer `UpdatedUtc`, and reports added, updated, unchanged and skipped entries without evicting local chats past the 20-conversation limit. **Delete all** removes every conversation for the current solution after confirmation and leaves one fresh empty chat. The Dashboard **Sessions** tab and its Git sync backend, settings and tests have been removed.

## Previously — 1.8.25 (2026-12-15)

Version **1.8.25** lets the agent's browser save the username and password submitted in its own Chromium window and fill them into the login form next time the same origin is visited. Both fields are stored locally with Windows DPAPI for the current account in `%LOCALAPPDATA%\LiteLLM.VisualStudio\browser-credentials.json`; the origin is stored plainly and lookups are exact `scheme://host[:port]` matches. Saved fields are filled only when empty, a different typed username is left alone, and multi-password forms are ignored. The credentials are never written into the chat, transcript, log or tool result — the transcript only names the site — and deleting the credentials file forgets every saved sign-in. Existing session cookies in the persistent browser profile continue to work as before.

## Previously — 1.8.24 (2026-12-15)

Version **1.8.24** restores the composer's white caret (`CaretBrush="White"`) so the cursor remains visible in the dark editor field as it was before the composer redesign.

## Previously — 1.8.23 (2026-12-15)

Version **1.8.23** refines the composer toolbar layout: wrapped selector rows now have clear vertical separation instead of touching, and the **Agent** mode selector uses the same sizing, spacing and selector style as the model controls.

## Previously — 1.8.22 (2026-12-15)

Version **1.8.22** refreshes the chat composer's design using native Visual Studio theme tokens. The composer card, **Plan** expander, prompt hint, toolbar selectors, MCP chip, status row, **Stop** and **Send** buttons now share rounded controls: the Plan bar has an accent checklist glyph and a chevron that flips when opened, each composer selector has a leading glyph, a rounded face and a drop-up list, and the Send button is a round accent button with a distinct outlined Stop pill beside the status. Behaviour, keyboard flow, chat persistence and all existing controls are unchanged.

## Previously — 1.8.21 (2026-12-15)

Version **1.8.21** adds **model variants** and OpenCode-style request overlays to the LiteLLM backend, using the same semantics as OpenCode V2. A model can offer named alternatives — a reasoning effort, a token budget, different parameters or headers — and the composer has a **Variant** selector beside the model picker. It lists `default` first and then the model's own variants; choosing `default` clears the variant. The selected variant is stored with the conversation (`model#variant`) while the global setting keeps the base model, and a variant that is no longer available is reported in the transcript instead of falling back silently. Each server's connection dialog now has a **Model variants and request overlays (JSON, optional)** box that accepts OpenCode's provider shape (`settings`, `headers`, `body`, and `models` with `capabilities.reasoning`, `variants`, `settings`, `headers`, `body` and `limit`); invalid JSON or an unknown key is refused with a sentence before the connection is saved.

Configuration follows OpenCode's overlay order: provider settings, then model settings, then the chosen variant; records merge recursively, arrays and scalars replace, header names merge case-insensitively and API-key authentication still wins. Provider-only keys (`baseURL`, `apiKey`, `timeout`, transport and TLS settings) are stripped from model and variant settings, and a variant cannot change the prompt cache. When a model lists reasoning efforts, generated variants for those efforts appear without any configuration; configured `variants` merge by id, and an explicit empty list turns them off. The request builder applies the resulting settings to the OpenAI-compatible payload, sends `body` as a final overlay, and sends model and variant headers on requests and retries. LiteLLM discovery now reads `/v1/model/info` (falling back to `/v1/models`), merges deployments of the same model, reads context/output limits and cost from the richer entry, and supports model references and variant selection with OpenCode's error sentences.

## Previously — 1.8.20 (2026-12-15)

Version **1.8.20** fixes **Tools > Options > LiteLLM > General** failing with "An error occurred loading this property page". The options page had no explicit GUID, so its type GUID changed when the assembly was rebuilt for a new version, while the packaged `.pkgdef` still held the GUID from an earlier build; Visual Studio registered the node under the old GUID and the package could not load it. The page GUID is now pinned and the VSIX build regenerates the `.pkgdef` every time. No feature or behaviour differs from 1.8.19.

## Previously — 1.8.19 (2026-12-15)

Version **1.8.19** is the 1.8.16 code unchanged with the version number raised, so the VSIX installer accepts it as an update over an already-installed 1.8.16 rather than reporting that the extension is installed already. Version **1.8.16** adds **Dashboard > Sessions — Conversations in Git**: a page that copies conversations to a branch of a repository you own and reads them back elsewhere. **Test connection** proves the address, the branch and the credentials and lists the repository's branches; **Push** writes the conversations the page lists; **Pull** adds or updates the chats the branch holds. It is a Dashboard page rather than an options page on purpose — applying options must not overwrite a configured repository.

The push runs in a dedicated clone under `%LOCALAPPDATA%\LiteLLM.VisualStudio\session-sync`, so the solution's working tree is never staged or changed. It writes one readable JSON file per conversation under `sessions/` plus `sessions.json`, stages only those, and leaves everything else on the branch alone. An empty **Branch** box means `sessions/yyyy-MM-dd-HH-mm-ss` in local time; a named branch is used as given. A new branch starts with an empty history, an existing one gets one commit on top, and the push is a normal fast-forward — never a force. If the branch moved while the push was being prepared, the page says so instead of overwriting it.

Authentication is one of three, because each sends something different: the **Git credential manager** uses what Git for Windows already stored and keeps no secret here; a **personal access token** is stored DPAPI-protected for the current Windows account and sent as a single Basic header, never inside the repository address; **SSH** uses the key `ssh` already offers, in `BatchMode`. Every command runs with `GIT_TERMINAL_PROMPT=0` and `GCM_INTERACTIVE=never`, so a missing credential fails with a sentence rather than waiting at a prompt that has no window.

A pull matches conversations by id and keeps the newer `UpdatedUtc`, so a local chat that is newer is not replaced; nothing local is deleted, and imports that would exceed a solution's 20 newest conversations are skipped and counted. The page names what a push writes — messages, tool output, attachment previews, plans, added folder paths — before the button is pressed, and a failure opens its own command log with the token and any URL credential redacted.

## Previously — 1.8.15 (2026-11-21)

Version **1.8.15** answers the sentence 1.8.14 left in place: «من امکان دیدن یا کلیک‌کردن داخل تب مرورگر و دسترسی به نشست حساب شما را ندارم». It was true of the old tool, and it is now false for the window the agent opens. **`browser`** drives a real Chromium window — Chrome or Edge — with a profile of its own under `%LOCALAPPDATA%\LiteLLM.VisualStudio\browser`. Sign in once in that window and the session is still there on the next message and after a restart.

Five actions, one tool: **open** navigates to an address, **read** returns the page's address, title and visible text, **click** presses a link or a button by the text you would read or by a CSS selector, **type** fills a field with the input event the page's own code listens for, and **script** runs JavaScript in the page. Because the script runs in the page's own origin, `await fetch('/api/…', {credentials:'same-origin'})` calls the site's own API with the signed-in cookies — including the HttpOnly ones no tool can read — so the account is used without its password ever entering the chat. Every action answers with the page as it is afterwards, and a long page says that its text was clipped.

The window the agent drives is not your browser: it never opens, reads or changes your normal Chrome profile. Driving that profile was refused instead — Chromium locks it while Chrome is running, and reaching into it would expose every site you are signed in to rather than the one page the turn was given. What you still do is sign in, once, in the agent's own window. The card names the action, the address and the model's selector, value or script, offers **Skip**, and appears for every action while **Confirm each command** is on; **Allow all** and **Enable terminal tools** apply to it exactly as they do to a command. On a machine with no Chrome or Edge the page is still opened in your own browser, and the result says plainly that nothing can read it.

The protocol is hand-rolled on the framework's own `ClientWebSocket` — no SDK, no new package, for the same reason MCP is hand-rolled. Every bound reports itself: twenty seconds for a browser that never says it started, the page read anyway with a note when it never says it has loaded, and the page's own first error line when a script throws. `open_browser` is gone; `browser` with action `open` is what replaced it.

## Previously — 1.8.14 (2026-11-21)

Version **1.8.14** gave the agent the one thing opencode could do in this situation and the extension could not: it could open your browser. The **`open_browser`** tool took one http or https address and handed it to the default browser through three roads in the order a person would try them: the Windows URL association, `cmd /c start`, and then the Chrome, Edge or Firefox installed on the machine. Its result told the model, correctly, that it could not read that tab, click in it, or use the cookies, tokens and account it held — which is the answer 1.8.15 replaced.

## Previously — 1.8.13 (2026-11-18)

Version **1.8.13** is the MCP fix. Asking for a Grafana tool was answered «خیر، ابزار Grafana MCP هنوز در ابزارهای این محیط موجود نیست» — and the answer was literally true: the tool was never in the request. Two independent causes, both reproduced against a real Grafana server (65 tools) and a real `settings.json`:

The per-turn cap was applied while the snapshot was built, so only the first sixteen tools alphabetically were kept — in dispatch and selection too, not only in what was offered. Those sixteen were `add_activity_to_incident`, `alerting_manage_*`, `create_*` and `delete_snapshot`, while `query_prometheus`, `query_loki_logs`, `search_dashboards`, `get_dashboard_by_uid` and `list_datasources` sat past the cut. The cap now bounds only the automatic offer — the definitions sent to a message that names no tool — and that default is 128, which is a whole ordinary server; the snapshot keeps every tool the servers listed, so a named `#server.tool` is always offered however long the list, and an offer the cap shortened says how many were left out. A saved 16, which every save wrote down while 16 was the default, is lifted to 128 once; a 16 chosen afterwards is kept.

The model's window was read only from `model_info.max_input_tokens`, and a LiteLLM gateway answers a flat `max_input_tokens` (`372000` for `cx/gpt-5.6-sol`). Unread, the turn fell back to 40 000 tokens — 55 616 characters — while the Grafana definitions alone are 73 047, so the request never fit and every round continued without MCP schemas instead, which the transcript said once and the model then repeated in its own words. The flat field is read now.

Measured after the fix, on the same machine and the same server: 65 tools in the snapshot, 65 definitions offered, all five reading tools present, the request 85 291 characters against 300 000, and a real `list_datasources` call returned its `prometheus` datasource. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.13** in Manage Extensions. Then verified live on 2026-11-18 in Visual Studio Insiders with 1.8.13 installed: the composer's MCP chip read **65 tools**; a message that mentioned MCP without naming a tool was offered the whole set and `list_datasources` returned the `prometheus` datasource; and a message that named `#Grafana_MCP.query_prometheus` — a tool that sat past the old alphabetical cut — ran three real PromQL queries, the last counting 2 106 `up` series with 28 down in `cluster="stage"`.

## Previously — 1.8.12 (2026-11-17)

Version **1.8.12** is what lets a turn actually run the project and test its services, designed the way opencode does it rather than as a set of extra tools. `run_powershell` and `run_cmd` gained `background`: with it the call returns at once with a shell id, a process id and the path of a log file, and the program keeps running - a web app, an API, a worker - instead of being killed by that call's own timeout. `read_file` opens that log from its end, which is where a program says it is ready, so readiness is read instead of guessed with a sleep; testing the service is `curl.exe` through `run_cmd`, with the status code, the headers and the body as the result, and a 400 or a 500 read as a result with its body rather than as a failed call. A shell belongs to the conversation, not to the turn, so the next message can still send the service another request. When one ends by itself the model is told in its next round and the transcript gets a row; a shell a turn leaves running is named at the end with the pid that stops it (`taskkill /PID <pid> /T /F`) instead of being stopped silently. Unlike opencode, a shell ending while the chat is idle does not start a turn of its own - the notice arrives with the next message - because a background program must not spend a model call the user did not make. `start_process`, `read_process`, `stop_process`, `list_processes` and `run_http_request` are gone: one command tool, one approval card that says when a command will stay running, and `EnableTerminalTools` still gates all of it. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.12** in Manage Extensions. Live visual IDE verification remains outstanding.

Version **1.8.12** also compacts a long conversation the way opencode does. When the prompt size the last response reported, plus an estimate of what has changed since, reaches the model's context window minus a buffer (the larger of 15% of the window and 16 000 tokens, or **Compaction buffer (tokens)** when that leaves room), the older part of the conversation is no longer replaced by a prose summary: it is folded into a structured checkpoint written to opencode's template — objective, requirements, decisions, work state (completed, active, blocked), next move, relevant files, important context — and the newest **Keep beside the checkpoint (tokens)** stay word for word beside it; 15 000 is the opencode default. An existing checkpoint is updated rather than replaced, so a requirement recorded three compactions ago is still in the request, and a reply that ignores the template gets one reminder before the earlier checkpoint is kept. The checkpoint travels as one `user` message wrapping `<conversation-checkpoint>`, in the request copy only — the chat and the saved conversation keep every message — and the message the turn is answering is pinned in front of the kept rounds, so a fold can cost the thread but never the question. A provider that rejects a round as too long no longer ends the turn: the conversation is folded further below the size that was refused and the same round is sent again, up to four times. **`/compact`** on the LiteLLM backend folds the conversation now, sends nothing and leaves the chat idle until the next message; it is also a row in the `/` menu. **Compact automatically** under **Tools > Options > LiteLLM > Context** can be turned off, in which case only `/compact` compacts.

Version **1.8.11** fixes what a long turn does when the older part of the conversation no longer fits: it is folded into a briefing, and a bad briefing could take the request with it. In a turn that kept running into the budget, each new briefing was written from the previous one plus the messages after it, and one of them answered pages of context with a single line — *We need continue investigating* — that no longer said what the user had asked for. Every later briefing inherited that loss, and the last rounds of that turn were told, truthfully, that the original request was absent from the retained context; the file attached to the message then landed on the briefing, which is why the model could say it had reviewed `StoreGroupService.cs` but had no request. Now the message the turn is answering is pinned verbatim in front of the kept rounds, whatever the briefing says, so a summary can cost the thread but never the request — and 1.8.12 keeps that pinning while replacing the briefing itself with a structured checkpoint. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.11** in Manage Extensions. Live visual IDE verification remains outstanding.

Version **1.8.10** lets a conversation remember what it was told about MCP once. «توی این چت کلا از mcp استفاده کن» — or "use MCP in this chat from now on" — is read from the message itself, with no switch to find: from the next turn on, that chat is offered the enabled servers' tools every time, as if *Offer tools only when the message asks* were off for that chat alone. The state is kept with the conversation rather than with the settings, so a new chat does not inherit it, and the opposite sentence — «دیگه از mcp استفاده نکن» or "don't use MCP in this chat anymore" — clears it, so a chat cannot be talked into a state it cannot be talked out of. A passing mention, a question about MCP and a pasted configuration sample change nothing; only a sentence that names MCP, says it is about this chat (or every turn, or from now on) and asks to use, offer, enable or switch it off counts. One row appears when the answer changes, not on every turn, and the MCP chip's tooltip names the state and the sentence that clears it. It is read only on the LiteLLM backend; the Claude CLI runs its own harness.

Version **1.8.9** is about a turn that stopped before it was sent: *Request context exceeds the 300000-character safety budget*, with the work already done and nothing sent. That budget was spent before the request existed — a share of the model's budget was reserved for the instructions and the tool schemas, and the transcript was shortened to what was left — so the size it was decided on was an estimate, and the estimate is a few thousand characters short of the request it describes. A finished request could therefore come out just over the line and be refused whole. The request is now measured after it is built, and what it is over by is taken out of the same place the estimate took it from: old tool results lose their bodies, the newest rounds are never touched, and no message is dropped, because every announced call must keep the result that answers it. Shortening also no longer depends on which message happens to push the total over — the largest message in a request is its system prompt and it sits at the head, so a transcript can go over on a message that may not be shortened, and it now gives way by the next old result instead of staying over with every result in full. When the schemas are the part that does not fit, the round continues without them rather than the turn ending: the built-in tools stay, the prompt is rebuilt without the MCP block, and the transcript says so once. Only if the request still does not fit — attachments larger than the budget, a session that has outgrown it — is the turn refused, and the message then names the size it reached and how much of it is messages and attachments versus tool schemas.

Version **1.8.8** is the half of the file-reference fix that was still missing. A reply names a file, not a path — `StoreGroupService.cs` for the one three folders down — and the click resolved that name against the solution root alone, so every file inside a folder was drawn as a link and answered *Referenced file was not found*. References are now matched against a list of the conversation's files, read once per workspace off the UI thread: the exact path wins, then a path written from part way down (`Services/StoreGroupService.cs`), then a bare name, and the shortest path wins between two files of the same name. An absolute path the reply wrote in full is never replaced by a file elsewhere, a file a turn creates is clickable in the same reply because the list is keyed on the edit count, and an added project's files are found by the name the chat shows. Measured against the conversation that reported this: 13 of its 18 references could not be opened under the old rule, and all 18 open now.

Version **1.8.7** makes a turn start answering sooner. Every turn used to re-read `tools/list`, `resources/list`, `resources/templates/list` and `prompts/list` from every connected MCP server — four round trips per server before the model was even asked — and each list is now read once per session and re-read only when the server reports a change or the connection restarts (the row ↻ in the Dashboard, or a changed connection). A message that says nothing about MCP is also offered none of the servers' tools, so an ordinary turn no longer carries up to sixteen schemas it will not use; a `#` token, a name, or the word MCP offers them for that turn, the composer's MCP chip says so in its tooltip, and **Offer tools only when the message asks** under **Tools > Options > LiteLLM > MCP** can be turned off to restore the older behaviour. That release also shortened the text of a reference whose name contains spaces, or that points into a drive-rooted folder with spaces; 1.8.8 is what makes the click open the file.

Version **1.8.6** makes a context summary readable: the **Context summarized** row opens to show what the briefing replaced (counts of your messages, replies and tool results, with the tool names), the briefing text itself, and a sentence confirming that the chat and the saved conversation keep every message. It also lets a conversation reach past the solution: the **Project** button in the chat header (a folder-with-plus glyph, beside Delete) adds another folder the agent may read and change, its files are addressed as `Folder/src/Foo.cs`, and `@`, `#`, the file picker and every file tool see them. The list belongs to the conversation, is capped at eight folders, and is refused with a reason when a folder is already reachable or contains an existing project. Commands, Git, and the automatic build and test check stay on the solution, as the prompt and the transcript rows say; on the Claude backend each added project is passed as `--add-dir`. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.6** in Manage Extensions. Live visual IDE verification remains outstanding.

Version **1.8.5** fixes Plan layout width and separates step markers from bidirectional text, placing Persian markers on the right and wrapping text right-aligned. English remains LTR. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.5** in Manage Extensions. Live visual IDE verification remains outstanding.

Version **1.8.4** automatically displays Persian/Arabic plan text RTL, including steps, explanations, manual input and step evidence. English and source diffs remain LTR. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.4** in Manage Extensions. Live visual IDE verification remains outstanding.

Version **1.8.3** adds agent-owned plans through LiteLLM `update_plan` and observation of Claude `TodoWrite` inputs. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.3** in Manage Extensions. Live IDE/provider verification remains outstanding.

Version **1.8.2** includes inline Changes/Plan sections and the green running indicator, removes the extra workspace buttons/features described below, and retains the 1.8.1 fixes. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.2** in Manage Extensions.

Patch **1.8.1** fixes cross-thread WPF access in streamed progress/Activity updates and removes **Refresh Models**, **Test Connection** and **Clear Chat** from Tools. Their Dashboard/in-chat alternatives remain. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.1** in Manage Extensions. The workspace features below were introduced in 1.8.0.

### Agent workspace

**Agent plans (1.8.3):** LiteLLM can publish and revise a structured plan with `update_plan`. Pending, in-progress and completed steps appear in the existing collapsible Plan panel and are saved per turn. Progress is model-reported, not user approval or verification. Manual plans are separate. Claude `TodoWrite` inputs are displayed when the CLI emits them; unsupported formats and prose are not guessed. Planning grants no tool permissions and is not guaranteed when the model/CLI does not emit a supported plan.

Version 1.8.2 uses inline UI rather than extra chat-header buttons:

- **Activity:** green dot inside chat; a green-circle glyph beside **LiteLLM Chat** in the caption while running without keyboard focus. Approval waiting is amber. The shell controls tab backgrounds, so the extension does not override their colours. No separate Activity window or sound.
- **Changes:** collapsed per-turn sections in the transcript, with expandable file diffs, native VS comparison and conflict-checked restore actions. In-memory LiteLLM file tools only—not Claude, terminal or MCP changes. Up to 20 turn entries; capped history is reported. Temporary diff files contain source under the user temp directory.
- **Plan:** collapsible panel above the composer, saved editable steps and explicit execution/review. User-authored/pasted, not automatically extracted from model output. A response ending does not prove a step passed. Plan constraints are guidance, not a sandbox or permission grant.

Queue, search/export/bookmarks, the context-share dialog and related-test selection have been removed. Existing conversation selection, model-aware request budgeting and full discovered post-build tests remain. Test reports disclose missing assemblies and the four-assembly cap.

**Auto-hide:** hiding an unpinned chat keeps its turn, busy state and pending approval cards alive. These UI/DTE flows still need manual Visual Studio verification; unit tests validate the extracted Core logic, not IDE interaction.

Version **1.8.12** is what lets a turn actually run the project and test its services, designed the way opencode does it rather than as a set of extra tools. `run_powershell` and `run_cmd` gained `background`: with it the call returns at once with a shell id, a process id and the path of a log file, and the program keeps running - a web app, an API, a worker - instead of being killed by that call's own timeout. `read_file` opens that log from its end, which is where a program says it is ready, so readiness is read instead of guessed with a sleep; testing the service is `curl.exe` through `run_cmd`, with the status code, the headers and the body as the result, and a 400 or a 500 read as a result with its body rather than as a failed call. A shell belongs to the conversation, not to the turn, so the next message can still send the service another request. When one ends by itself the model is told in its next round and the transcript gets a row; a shell a turn leaves running is named at the end with the pid that stops it (`taskkill /PID <pid> /T /F`) instead of being stopped silently. Unlike opencode, a shell ending while the chat is idle does not start a turn of its own - the notice arrives with the next message - because a background program must not spend a model call the user did not make. `start_process`, `read_process`, `stop_process`, `list_processes` and `run_http_request` are gone: one command tool, one approval card that says when a command will stay running, and `EnableTerminalTools` still gates all of it. Install `LiteLLM.VisualStudio.vsix` and verify **1.8.12** in Manage Extensions. Live visual IDE verification remains outstanding.

Version **1.8.12** also compacts a long conversation the way opencode does. When the prompt size the last response reported, plus an estimate of what has changed since, reaches the model's context window minus a buffer (the larger of 15% of the window and 16 000 tokens, or **Compaction buffer (tokens)** when that leaves room), the older part of the conversation is no longer replaced by a prose summary: it is folded into a structured checkpoint written to opencode's template — objective, requirements, decisions, work state (completed, active, blocked), next move, relevant files, important context — and the newest **Keep beside the checkpoint (tokens)** stay word for word beside it; 15 000 is the opencode default. An existing checkpoint is updated rather than replaced, so a requirement recorded three compactions ago is still in the request, and a reply that ignores the template gets one reminder before the earlier checkpoint is kept. The checkpoint travels as one `user` message wrapping `<conversation-checkpoint>`, in the request copy only — the chat and the saved conversation keep every message — and the message the turn is answering is pinned in front of the kept rounds, so a fold can cost the thread but never the question. A provider that rejects a round as too long no longer ends the turn: the conversation is folded further below the size that was refused and the same round is sent again, up to four times. **`/compact`** on the LiteLLM backend folds the conversation now, sends nothing and leaves the chat idle until the next message; it is also a row in the `/` menu. **Compact automatically** under **Tools > Options > LiteLLM > Context** can be turned off, in which case only `/compact` compacts.

For installation use **`LiteLLM.VisualStudio.vsix`**. Close Visual Studio, run the installer, reopen and confirm **1.8.27** under **Extensions > Manage Extensions > Installed**. Older filename-suffixed installers are not current output; replacing a VSIX does not update a running IDE.

## Requirements

- Visual Studio 2022 (17.x) or later, including Visual Studio 2026 (18.x).
- Windows 10 or 11 (x64).
- .NET Framework 4.8, which is included with Windows and Visual Studio.
- A reachable LiteLLM or OpenAI-compatible API exposing:
  - `GET /v1/models`
  - `POST /v1/chat/completions`

The extension supports Visual Studio Community, Professional, and Enterprise editions. It does not provide an API key, model, or cloud account.

The Claude Code backend is optional and needs the Claude Code CLI installed and signed in. MCP support is optional; the servers are yours, and they run only when you enable them. Running the solution's tests after an edit also needs `vstest.console.exe`, which ships with Visual Studio's test tools.

## Getting started

1. Install **LiteLLM Chat for Visual Studio** from the Visual Studio Marketplace.
2. Open **Tools > LiteLLM: Open Dashboard**.
3. Add a server:
   - Give it a descriptive name.
   - Enter the base URL, for example `http://localhost:4000`.
   - Enter an optional API key.
4. Select **Test**, then refresh and enable the models you want to use.
5. Open **Tools > LiteLLM: Open Chat**.
6. Select a conversation, model, and chat mode, then send a prompt.

For a standard LiteLLM proxy, use the proxy base URL without appending `/v1` if the extension is already adding the API path.

To use Claude Code instead, choose **Claude Code** in the chat's backend selector and set the executable under **Tools > Options > LiteLLM > General**, category **Claude Code**. To use MCP servers, add them on **Dashboard > MCP** and tick the ones the LiteLLM backend should connect.

## Chat modes

### Ask

Use Ask for explanations, code questions, documentation, debugging guidance, and general assistance. Ask mode is read-only: it does not inspect or modify workspace files through tools.

### Agent

Use Agent when you want the assistant to work on the solution. The agent can inspect relevant files, search the codebase, open files in the editor, apply requested edits, and verify the result. It works iteratively and reports the actions it completed.

When file editing is enabled, edits are applied to the workspace rather than printed as snippets. Each edit can be reviewed from the chat, copied as a diff, or undone.

### Plan

Use Plan when you want analysis before implementation. The assistant investigates the workspace as needed and returns a structured implementation plan. Plan mode does not modify files and asks for confirmation before implementation.

Plan text follows its own direction: Persian and Arabic steps read right-to-left with their marker on the right, English stays left-to-right, and source diffs remain left-to-right.

## Execution backends

The backend selector in the chat header is independent of the Ask, Agent, and Plan modes on the LiteLLM path.

- **LiteLLM** (the default) runs the extension's own agent loop against your OpenAI-compatible endpoint. Workspace tools, edit and command approval cards, MCP approval cards, build and test verification all belong to this path.
- **Claude Code** starts one `claude -p` process per submitted turn with streamed JSON output. It uses Claude's own tools and permissions; configure the executable and permission lists under **Tools > Options > LiteLLM > General**, category **Claude Code**. The CLI uses `--permission-mode dontAsk`: allowlisting is automatic approval, not the extension's per-call card. Configured write tools require editing on and per-edit confirmation off, unless explicit Agent turn-level editing consent is given as described below. Broad Bash requires terminal tools on and per-command confirmation off; the packaged Git wrapper uses a narrow rule instead. **Stop** ends the process tree. `/` lists Claude's prompt-invoked commands, and a conversation resumes only after Claude returns a session ID.

Claude Code is a separate program: it needs its own installation and sign-in, and what it is sent is governed by Anthropic's terms rather than by your LiteLLM gateway.

In **Agent** mode, the extension offers explicit **turn-level editing consent** when settings would otherwise keep Claude read-only. Accepting enables `Edit`, `Write` and `NotebookEdit` for that run only, without changing saved settings or granting general shell access. This is not per-edit confirmation; explicit disallowed tools still win. The packaged `LiteLLM.GitWrapper.exe` provides a narrow confirmed Git/GitLab path without broadly allowlisting Bash.

Progress includes startup hooks, connection, API retries and tool activity. An `authentication_failed` retry is surfaced as an actionable failure rather than a silent Thinking state. Claude retains its own model/provider credentials and context management: LiteLLM keys, RTK filtering and the extension's compaction do not configure its harness.

## Context and attachments

The composer supports VS Code-style context attachment:

- **Active file**: optionally follows the file currently open in the editor.
- **Files and folders**: searchable multi-select over the solution and the project folders added to this conversation.
- **Selection**: sends the current editor selection.
- **Problems**: sends available errors and warnings from Visual Studio's Error List.
- **MCP resources**: text resources exposed by connected servers appear above the solution's files in the `@` list.

Type `@` at the start of a word to search the solution's files and the added projects' files from the keyboard. The list narrows as you type, Up/Down moves through it, and Enter or Tab chooses a file. The file is attached as a chip and the `@` text is taken out of your prompt, so the message reads as you wrote it.

Use the paperclip/context button or type `#` at the beginning of a word to open the full multi-select picker. Attached files are represented by compact chips above the composer. Click a chip to open its file or use `×` to remove it.

On the LiteLLM backend with MCP tools connected, `#` first offers the servers' tools, and its last row, **Files & Folders…**, opens the file picker. On the Claude backend, or with no MCP tools connected, `#` opens that picker directly. See [MCP servers](#mcp-servers).

When tool calling is enabled, file contents are read on demand. When tool calling is disabled, bounded file excerpts are included only for the current request. Conversation history stores bounded context data rather than an unbounded copy of the workspace.

### Model-aware budgets and compaction (LiteLLM)

Before compacting history, the extension counts serialized system instructions, attachments and the offered tool schemas, including the MCP selection for this turn. The remaining allowance is used for compacting old rounds into a checkpoint and shortening old tool results. Call/result pairing and protected recent rounds remain intact; only the request copy changes, not the saved or displayed transcript. The final serialized request is measured again; if it is still over the estimate it is sent anyway, and a provider "too long" rejection folds the older conversation and resends the same round.

Model capacity comes from optional `/v1/models` fields (`context_window`, `context_length`, `max_model_len`, `model_info.max_input_tokens`, or a flat `max_input_tokens`, which is what a LiteLLM gateway returns). **Tools > Options > LiteLLM > General**, category **Context**, provides:

- **Fallback context tokens:** `128000` by default when metadata is absent. This is an assumption to check against your endpoint, not an automatically discovered capacity.
- **Model context overrides:** semicolon-separated `model-id=tokens` entries, such as `model-a=32768;model-b=200000`; server-specific model keys also work. Overrides take precedence over reported metadata.

**Maximum tokens** (`Tools > Options > LiteLLM > General`, Chat category) controls the output allowance sent as `max_tokens`. `0` (the default) uses the selected model's reported output limit (LiteLLM `/v1/model/info` `max_output_tokens` or `limit.output`), falling back to 32000 tokens when the server reports none. A positive value overrides it for every model. The old 8192 default is lifted to automatic once; a value chosen afterwards, including 8192, is kept.

The estimate reserves the effective output allowance (a positive override, or the model's output limit — capped at half a small window in automatic mode so an unknown fallback cannot swallow it) plus 10% headroom (at least 1024 tokens) and allows two serialized characters per remaining token. There is no separate fixed character ceiling: a large model's window is used to its actual size. This is not exact tokenization: non-Latin/token-dense inputs can still exceed the provider's actual limit. The Context row reports estimated request/history allowances; usage accounting remains based on actual server-reported tokens. An over-allowance request is still sent for the provider to decide; tools are narrowed only when dropping MCP schemas actually makes it fit, and are never silently removed otherwise.

For example, a 32768-token model with 8192 response tokens reserved has an estimated **42600-character** request allowance after headroom; fixed instructions and tool schemas consume part of that before history is budgeted. Refresh models to retrieve updated capacity metadata, or set an accurate override when metadata is absent or incorrect. Raising an assumed capacity cannot extend the provider's actual context window.

When older rounds are folded into a checkpoint, the transcript gains a **Compacted** row that opens to show what it covered — how many of your messages, replies and tool results, and which tools — the checkpoint the model was given instead, and a sentence confirming that the chat and the saved conversation keep every message. Only the request copy carries the checkpoint; the window and the stored session still hold every message, and the row comes back with them when the conversation is reopened. The three **Context** options decide when it happens and how much stays word for word: **Compact automatically**, **Keep beside the checkpoint (tokens)** (15 000 by default) and **Compaction buffer (tokens)** (0 means the larger of 15% of the window and 16 000). The decision is measured: the prompt size the last response reported plus two characters per token for what has changed since. A provider rejection is answered by folding the older conversation further and sending the same round again, up to four attempts.

## MCP servers

The extension is an MCP client. Any stdio, Streamable HTTP, or legacy HTTP+SSE server can be added on **Dashboard > MCP**. Servers are only started when you enable them; a `.mcp.json` file in the repository is never loaded on its own.

- **Add, edit, test.** The server dialog changes with the transport: a command, arguments and environment for stdio; a URL, headers, bearer token or OAuth sign-in for HTTP. **Test connection** starts the server and lists its tools so the allow lists can be filled from real names.
- **Enable, disable, refresh.** Each row has a checkbox and a ↻. Ticking a server connects it at once, and a ticked server is connected again when the chat window opens, so a restart does not mean reconnecting each one by hand. Unticking disconnects it immediately. **↻** is a full reconnect: the session — and any stdio process — is dropped, started again, and its tools, resources and prompts are re-read. **Refresh** in the page header only re-reads the page. These controls drive the LiteLLM backend; the Claude CLI starts its own connections.
- **Import and export.** **Import JSON…** accepts Claude/Cursor `mcpServers`, OpenCode-style `mcp.servers` or `mcp` maps, standalone named maps and single-server objects. A local `command` may be a string plus `args` or an executable-first argv array; `environment` and `env` are supported. Nothing launches until you review and enable each entry. **Export JSON…** writes Claude-compatible configuration without secrets. This does not emulate OpenCode's Code Mode or every field in its configuration.
- **Approval.** Every MCP tool call asks first, showing the server, the tool, its risk hints and its arguments with secret-looking values redacted. **Always allow this tool** writes to that server's allow list. A tool the server marks read-only runs without a card only when both the global switch and the server's own switch are on; destructive and open-world tools always ask. A denied call is still answered in the conversation, so the transcript stays valid.
- **Browse.** The detail pane lists tools, resources, prompts and the server's log. **Browse…** opens a larger window with a form generated from each tool's input schema, a resource reader, a prompt form and the live log.
- **Resources in the composer.** Type `@` and choose one of a connected server's resources to attach its text as a context chip.
- **Prompts in the composer.** On the LiteLLM backend, `/` at the start of a line lists `/compact` and the connected servers' prompts. Choosing a prompt opens its argument form and inserts the text the server composed into the composer, to edit before sending; choosing `/compact` writes the command, which folds the conversation and sends nothing.
- **Tools in the composer.** On the LiteLLM backend, `#` lists the connected servers' tools, filtered as you type; Enter or Tab inserts a server-qualified token such as `#Server.tool`. Those tokens are the turn's selection: the MCP tools offered to the model are narrowed to exactly the ones named, while the built-in tools stay. A name typed without the picker also resolves. A name that matches nothing draws a row saying so but does not take the turn's other tools away. A message that mentions MCP without naming a tool is offered the server's tools up to **Maximum tools per turn** (128 by default); a tool that is named is always offered however long the server's list is, and a shortened list says how many were left out.
- **Logging.** `logging` messages and stderr go to the server's **Log** tab and, for warnings and errors, to **View > Output > LiteLLM**. Values that look like credentials are masked before they are stored in either place.
- **OAuth.** HTTP servers that advertise protected-resource metadata can be signed in to from the MCP page with PKCE in the system browser; tokens are kept under `%LOCALAPPDATA%\LiteLLM.VisualStudio\mcp-tokens.json` protected with Windows Data Protection.

**The Claude backend** is given the servers marked **Expose to Claude** through a per-run `--mcp-config` file under `%LOCALAPPDATA%`, deleted when the turn ends. Because the CLI runs with `--permission-mode dontAsk`, the extension cannot show its own per-call card inside it; only tools the policy already resolves to *allow* are put in `--allowedTools`, and everything else is reported by the CLI as denied. Use the LiteLLM backend when the per-call card matters.

Global switches — enable MCP, the read-only exception, sampling, elicitation, roots, timeouts, the automatic per-turn tool cap and the strict Claude configuration — are under **Tools > Options > LiteLLM > General**, category **MCP**. A cap of 16 saved by an older build is lifted to 128 once, because 16 was then the default rather than a choice.

> MCP servers are programs or services you choose to trust. A stdio server runs on your machine with your permissions, and an HTTP server receives the arguments the assistant sends it. Enable only servers you trust, and read the approval card before allowing a call.

### Local EXE example — no HTTP required

Save a JSON file like this, replacing the path with your actual installation, then use **Dashboard > MCP > Import JSON…**:

```json
{
  "codebase-memory-mcp": {
    "type": "local",
    "command": ["C:/Tools/codebase-memory-mcp/codebase-memory-mcp.exe"]
  }
}
```

The EXE communicates over **stdio**. The first array item is the executable; remaining items are exact arguments, not shell text. Review the imported entry, enable MCP globally if needed, then tick the server to launch/connect it. No URL is required. The solution directory is the default process working directory; importing alone starts nothing.

## Agent Skills

Skills are folders containing `SKILL.md` with a name, description and instructions. **Dashboard > Skills** supports search, enable/disable, refresh, creation, import from a folder or a single file, editing, deletion and optional AI-generated drafts. **Import** opens a menu with **From skill file… (SKILL.md)** and **From skill folder…**. A file import reads its frontmatter, creates a folder named for the skill in the chosen Personal or Project scope, and copies only that file as `SKILL.md`; folder import copies the folder and its resources. Neither follows links, and an existing skill is replaced only after confirmation. Personal skills live in `%USERPROFILE%\.llm123\skills`; project discovery includes `.agents/skills` and optional `.github/skills` / `.claude/skills`. Duplicate definitions display their precedence rather than silently disappearing.

Select skills from `/`, use `/skill name your request`, or let the LiteLLM model load relevant skills from their descriptions when automatic selection is enabled. Claude uses native discovery where possible instead of receiving duplicate bodies. Skills provide guidance, not permissions: importing a skill never runs its scripts or bypasses confirmation. See [SKILLS.md](SKILLS.md) for details.

## Workspace tools

In Agent mode, the assistant can use tools for:

- Finding the active file and selected text.
- Listing files across the solution and any added project folder.
- Searching text across supported source files in all of them.
- Reading bounded line ranges.
- Opening a file at a specified line.
- Creating files and directories.
- Applying patches and replacing exact text.
- Reviewing and undoing applied edits.

Workspace paths are confined to the open solution and the project folders added to this conversation. Paths outside them and directory traversal attempts are rejected.

Workspace file tools also reject reparse-point/junction paths, per folder. This boundary is not a sandbox for approved terminal commands, the CLI wrapper or MCP programs, which run with your permissions.

With terminal tools enabled, LiteLLM Agent mode adds a dedicated, shell-free `run_git` tool. It accepts exact argument arrays (and legacy strings), confirms every command, follows Git's configured push/upstream remote precedence, and selects push versus fetch URLs correctly. Recognized GitHub/GitLab credential failures can offer a separately confirmed browser login through `gh` or `glab`; self-hosted providers require a conservative host-scoped CLI probe. The remote protocol is preserved where supported, sensitive diagnostics are redacted, and a successful login permits exactly one retry of the unchanged Git command. Claude Code remains an independent subprocess and does not receive this Visual Studio tool; general Bash is not auto-enabled as a workaround.

### Projects beyond the solution

**Project** in the chat header — a folder-with-plus button beside **Delete**, deliberately not the plain `＋` of **New chat** — adds another folder this conversation may read and change. Files there are addressed as `Folder/src/Foo.cs`, in tool calls and in the transcript alike. A path with no such prefix is the solution's, and the solution wins a path it already has, so a solution folder that shares the added folder's name keeps its meaning; two added folders with the same name are numbered (`App (2)`).

The list is per conversation and saved with it, capped at eight folders, and refuses — with the reason — a folder that is already reachable or that contains one already in the list. File tools, the `@` list, the file picker and `open_file` all accept the added folders; `list_files` and `search_files` with no path cover every folder and name the ones they searched. Commands, Git and GitLab still run from the solution, and the automatic build and test check covers the solution only — the turn's instructions and the row drawn when a folder is added both say so; ask the agent to run an added folder's own build command to verify it. On the Claude backend each added folder is passed as `--add-dir`. Removing a folder stops further access to it; edits already applied remain applied.

### GitLab CLI and automatic browser sign-in

The shell-free **`run_glab`** tool exposes the installed CLI's command set, including merge requests, issues, CI/pipelines, releases, API and authentication. Pass an exact array, for example:

```json
{"arguments":["mr","create","--source-branch","feature/example","--target-branch","main","--title","Example","--description","Summary"]}
```

Install `glab` separately. Commands require confirmation; account/project permissions still apply. For remote operations the extension detects the host from explicit `--hostname`/`--repo`, `GITLAB_HOST` or `origin`, checks credentials and, when necessary, offers a separately approved **visible browser-OAuth login window**. Complete any CLI/browser prompts there; no login command or token needs to be pasted into chat. Credentials are checked again before the original command executes once. A declined/failed login does not run the pending operation, and ambiguous API failures do not trigger mutation retries. A GitHub origin requires an explicit GitLab target rather than guessing.

The executable can be resolved from trusted absolute installation/PATH locations, including `%USERPROFILE%\.local\bin\glab.exe`. Claude uses the same confirmation/sign-in flow through `LiteLLM.GitWrapper.exe --glab <arguments>`. Installing or building the extension does not create an MR, grant GitLab permissions or install the CLI.

### The agent's browser

**`browser`** — offered with the terminal tools and asked about on a card for every action — drives a real Chrome or Edge window with a profile of its own at `%LOCALAPPDATA%\LiteLLM.VisualStudio\browser`. The profile is the point: sign in to Grafana once in that window and the next message, and the next launch of Visual Studio, are already signed in. Your own browser is never opened, read or changed by it.

Its actions are `open` (navigate to an address), `read` (the page's address, title and visible text), `click` (a link or button, by the text you would read or by a CSS selector), `type` (fill a field with the input event the page itself listens for) and `script` (run JavaScript in the page). A script that calls `fetch('/api/…', {credentials:'same-origin'})` runs in the page's own origin with the session's cookies — including HttpOnly ones no tool can read — which is how the account is used without its password ever entering the chat. The card names the action, the address and the selector, value or script, and offers **Skip**; **Allow all** and **Confirm each command** apply to it exactly as they do to a command.

The address is checked before anything else: only http and https, never `file:` or `javascript:`. A browser that never reports itself within twenty seconds says which profile to close, a page that never says it has loaded is read anyway with a note saying so, and a script that throws answers with the page's own first error line. On a machine with no Chrome or Edge the page is still opened in your own browser through the Windows association and the result says plainly that no tool can read it. The Claude backend runs the CLI's own harness and does not get this tool.

### Optional RTK compression (LiteLLM only)

Under **Tools > Options > LiteLLM > General**, category **Terminal**, **RTK output** offers **Auto** (default) or **Off**. There is no RTK Dashboard tab. Install RTK separately under `%ProgramFiles%\rtk\rtk.exe`; the automatic helper does not search PATH or the repository.

Auto filters captured stdout with `rtk pipe` for successful simple `git status`, `git log` and `git diff` commands, including `run_git`. Outputs below 1000 characters, complex/quoted shell expressions, machine-readable format flags, failed/cancelled/timed-out results and already truncated output stay raw. Claude, GitLab mutations and automatic build/test parsers are excluded.

The approved command executes once: original stderr, exit status, timeout and cancellation remain authoritative. RTK runs as a bounded five-second output filter outside the repository. Missing/broken RTK or ineffective filtering retains raw output without rerunning the command. Tool rows show **RTK** or **RTK kept raw** when attempted, and **Copy full detail** exposes bounded raw stdout. RTK reduces individual outputs; history compaction is separate, and no exact token savings are promised.

## Editing and permissions

Open **Tools > Options > LiteLLM** to configure tool calling and file editing.

- Disable **Enable file editing** to make the assistant read-only.
- Enable **Confirm before each edit** to review a proposed diff before it is applied.
- Use **Allow** or **Skip** for each proposed edit.
- Use Visual Studio **Undo** or the edit row's **Undo this edit** command to revert an applied change.
- After the assistant changes a file, the solution is built automatically and the result appears as its own row in the chat. Any errors are handed straight back to the assistant, which fixes them and is built again — up to three times in a turn. This is on by default in Agent mode as **Verify the build after edits**, and it runs Visual Studio's own **Build Solution**, so a solution of any project type is built the way its project system expects rather than by a compiler-specific command.
- **Verify the tests after edits** (off by default) runs the solution's test projects once a build has passed in the same round and hands any failures back to the assistant. It never runs against assemblies from an earlier round, and it needs **Verify the build after edits**. A solution with no test project is left alone; a test run that could not start or reported nothing gets its own row saying so rather than counting as a pass.
- **Tool-round wrap-up limit** (default 0 = no limit) optionally caps tool rounds. When a positive limit is reached, the next step removes the tools and adds opencode's maximum-steps instruction so the model finishes with a summary; your next message starts a fresh allowance. There is no Continue/Stop card.

Build verification uses Visual Studio's success/cancellation events, not an empty Error List. **Failed, cancelled, unavailable and timed-out** builds never authorize tests; contradictory error diagnostics also block them. The current Error List is read as a standing system-prompt note each round, not saved as history or treated as evidence of a new build.

Permission switches are checked at dispatch as well as when offering tools. Missing edit/command approval handlers deny execution, and directory creation requires approval. Denied calls still receive tool responses so the transcript remains valid. Edit revision tracking is monotonic despite a capped undo history.

## Clickable references

A reply is not a dead document. File paths and `path:line` references open at that line in the editor, and a file named on its own is looked up among the conversation's files — `StoreGroupService.cs` opens the one in `src/StoreGrouper/Services/`, a path written from part way down opens the file it ends with, and the shortest path wins when two files share a name; a full path the reply wrote is never swapped for a file elsewhere. When the open solution has been indexed, C# types and members named in a reply become links too: a dotted name such as `ChatStateLimits.Sanitize`, or a whole inline-code identifier such as `ResponseParser`, jumps to its declaration, and the tooltip names the file and line first. A name the solution does not declare — or a word that merely looks like one — stays ordinary text, so a link always goes somewhere. The index is built in the background from the solution's `.cs` files, rebuilt when a different solution is opened or a turn has edited files, and replies already on screen gain their links when it is ready.

Clicking a link never scrolls the transcript: the chat stays where you were reading.

## Conversations and controls

- Press **Enter** to send.
- Press **Shift+Enter** for a new line.
- **Stop** cancels an active response.
- **New chat** starts an independent conversation.
- **Delete** removes the selected conversation after confirmation.
- **Export** writes the current conversation or every non-empty conversation to a plain-text JSON file; **Import** merges such a file by id, keeping the newer copy and reporting what was added, updated, unchanged or skipped; **Delete all** removes every conversation for the solution after confirmation and leaves one fresh empty chat.
- **Project** (folder-with-plus, beside Delete) adds or removes a folder this conversation may work in; see [Projects beyond the solution](#projects-beyond-the-solution).
- **Retry response** regenerates the latest completed or failed turn, including its prompt and attachments.
- **Compacted** rows open on click: they name what the checkpoint replaced, show the structured checkpoint the model received instead, and state that the chat and the saved conversation keep every message.
- Assistant responses can be selected and copied. Right-click a response for Copy message, Retry response, request/response diagnostics, and related actions.
- The composer's menu (☰) has **History — ignore earlier turns in this chat** (LiteLLM backend). With it on, the window and the saved conversation keep every message, but the next request contains only the current turn and its own tool calls and results. A **History off** chip above the composer shows the state and offers `×` to turn it back on. The switch is read at the start of a turn, so changing it mid-turn affects the next one.

The composer, assistant responses and plan steps use right-to-left layout when appropriate, so Persian, Arabic, Hebrew, English, and mixed-script text remain readable. Code blocks and source diffs remain left-to-right for accurate source-code reading.

Saving an active pending/streaming turn preserves its state; interrupted-turn recovery runs when stored sessions are loaded, not during every save. This prevents an in-progress response from being marked cancelled merely because the conversation was saved.

**Auto-hide lifecycle fix:** an unpinned chat can hide while its turn continues. Reopening keeps live messages, busy state and approval cards. Hiding never grants permission. Actual tool-window disposal cancels and releases handlers; WPF `Unloaded` does not. Manual IDE verification is still required.

## Conversation export, import and delete-all

The chat header's **⋯** menu carries **Export**, **Import** and **Delete all** beside the picker and the single-conversation actions; the toolbar itself stays to the session picker, prompt list, New chat, Delete and Project chip. The Dashboard has no Sessions page: Git sync and its repository settings were removed from both the UI and backend.

- **Export:** choose the current conversation or every non-empty conversation for this solution. One readable JSON file is written with a format marker and version. It is plain text — prompts, replies, tool output, attachment previews, plans and added folder paths are included — and the dialog and result say so.
- **Import:** reads that JSON file back into the current solution. It accepts the format and version it knows, bounds the file size and conversation count, normalizes every conversation through the same limits as stored sessions, recovers interrupted turns as cancelled, and reports added, updated, unchanged, skipped and unreadable entries.
- **Merge:** a conversation is matched by id and the newer `UpdatedUtc` wins; an older copy is left alone. New chats that do not fit the solution's 20-conversation limit are skipped and counted rather than evicting a local conversation.
- **Delete all:** removes every conversation for the current solution after one confirmation and leaves one fresh empty chat. The composer draft is kept, as it is for deleting a single conversation.
- **Both backends are included.** The transfer works on the stored conversations, so a chat from either backend exports and imports; no agent tool or approval path is involved.

## Token usage

The Dashboard's model list shows what each model has used, counted from the usage each server reported for its replies: total tokens, the input/output split, the number of turns, and when it was last used. The caption above the list sums every model.

The counts are a floor, not an estimate: a turn whose server reported no usage is not recorded as zero, and the Dashboard says so. The totals live in `%LOCALAPPDATA%\LiteLLM.VisualStudio\token-usage.json`, so deleting a conversation does not shrink them. Tokens are not converted to money — the extension does not know your prices. The Claude backend does not write to this ledger.

## Configuration

The Dashboard manages servers, models, MCP servers and the model list. **Tools > Options > LiteLLM** manages behavior such as:

- Request timeout.
- Streaming responses.
- Temperature and maximum tokens.
- Reasoning visibility.
- Tool calling.
- File editing, edit confirmation, build verification, and test verification.
- Tool-round wrap-up limit (0 = no limit).
- MCP switches and limits.
- Claude Code executable and permission lists.
- Logging and context behavior.
- Model context fallback and per-model capacity overrides.
- RTK Auto/Off output filtering.

API keys and MCP secrets are protected with Windows DPAPI for the current Windows user. Settings, conversations and the usage ledger are stored locally under `%LOCALAPPDATA%\LiteLLM.VisualStudio`. The extension does not send data to a service operated by the extension author; prompts and attached context are sent to the endpoint you configure — or, on the Claude backend, to the Claude Code CLI you launch.

## Privacy and security

- Requests are sent to your configured server only. On the Claude Code backend, the turn is handled by your Claude Code installation under your own account.
- API keys and MCP secrets are encrypted for the current Windows user, are not intentionally written to logs, and are omitted from exported MCP configuration.
- Workspace tools are restricted to the open solution and the project folders you added to that conversation by name; the list belongs to the conversation and removing a folder takes effect at once.
- File editing can be disabled globally or confirmed per edit. MCP tool calls are confirmed per call unless the server's read-only tool and both switches allow otherwise.
- A stdio MCP server runs as a process on your machine; an HTTP MCP server receives the arguments the assistant sends. No server is started or connected unless you enabled it.
- Conversation history and the usage ledger are stored locally and should be treated as sensitive because they may contain prompts, responses, file paths, and selected context.
- Conversations exported to a JSON file are written as plain text — tool output, attachment previews, plans and added folder paths included — so treat access to the file as access to the conversation contents. Imported files are validated and normalized before they reach the chat list.
- Your configured LiteLLM gateway, model provider, MCP servers, and the Claude Code service may retain or process requests according to their own policies. Review those policies before sending confidential source code.

## Troubleshooting

### No models appear

Verify the server base URL, confirm that `/v1/models` is reachable, enable the server, and select Refresh in the Dashboard.

### Authentication fails

Check the API key and the gateway's authentication configuration. A blank key preserves an existing saved key; remove and recreate the server if you need to remove it.

### A request returns 404

Check whether the configured URL already includes `/v1`. The extension expects a base URL and builds the OpenAI-compatible routes itself.

### Requests time out

Increase the request timeout in **Tools > Options > LiteLLM** and inspect **View > Output > LiteLLM** for diagnostics.

### An MCP server does not connect

Press ↻ on its row after fixing the command or URL. The row keeps naming the last failure, and the detail pane explains a disabled server or globally disabled MCP. A stdio server's stderr appears on its **Log** tab.

### Claude Code does not start

Confirm the executable under **Tools > Options > LiteLLM > General**, category **Claude Code**, resolves on `PATH` (or give its full path) and that the CLI is signed in. The turn's failure row and **View > Output > LiteLLM** report what the process said.

### Claude remains on Thinking or reports authentication failure

Inspect progress and failure rows. Startup hooks/MCP can delay startup; `authentication_failed` API retries now stop with an explanation. Check Claude's own selected model, provider and credentials. A successful `claude auth status` does not prove a custom provider accepts the request; LiteLLM keys do not configure Claude.

### Provider says the request is too long

The request was sent and the provider rejected its context size. The extension folds the older conversation and resends the same round (up to four attempts). If it still fails, start a new chat, remove attachments or use `/compact`; verify the Context fallback/overrides against your provider. Fixed instructions and protected recent rounds cannot always be reduced by compaction.

### RTK does not appear

Find **RTK output** under **Tools > Options > LiteLLM > General**, category **Terminal**. It has no dedicated Dashboard tab. It is LiteLLM-only and does not filter small/unsupported commands; check the RTK installation path and tool-row details.

### Class and method links do not appear

Links need an open solution with at least one `.cs` file and a finished background index; the first build can take a moment on a large tree. A name the solution does not declare stays plain text by design.

### The agent does not edit files

Confirm that Agent mode is selected, file editing is enabled, and the configured model supports tool calling. Ask mode and Plan mode are intentionally non-editing, and the Claude backend follows Claude's own permissions.

### A file in another project is not found

Use **Project** in the header to add that folder to *this* conversation; the list is per conversation, so a folder added to another chat does not carry over. Its files are addressed with the folder's name in front (`OtherApp/src/Foo.cs`). A path with no prefix is looked for in the solution first, and a name the solution already has resolves there. Commands and the automatic build/test check stay anchored to the solution even with a folder added.

## Support and feedback

Please report bugs and feature requests in the project's GitHub repository:

<https://github.com/esmailh/LiteLLMChat.VisualStudio/issues>

When reporting a problem, include the Visual Studio version, extension version, backend (LiteLLM or Claude), model/gateway type, and relevant LiteLLM Output diagnostics. Never include API keys or confidential source code.

## License

MIT. The full text ships with the extension as `LICENSE.txt` and is available at:

<https://github.com/esmailh/LiteLLMChat.VisualStudio/blob/main/LICENSE.txt>
