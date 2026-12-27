using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using LiteLLM.Core;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Newtonsoft.Json.Linq;

namespace LiteLLM.VisualStudio;

internal sealed class ExtensionServices : IDisposable
{
    private readonly AsyncPackage _package;
    private readonly SettingsStore _store = new SettingsStore();
    private readonly LiteLlmClient _client = new LiteLlmClient();
    private readonly ChatSessionWriter _sessionWriter = new ChatSessionWriter();
    internal readonly ModelCatalog Catalog = new ModelCatalog();
    internal ChatSessionStore SessionStore { get; private set; } = new ChatSessionStore(ChatSessionStore.ScopedPath(""));
    private string _sessionScope = "";
    internal UserSettings Settings { get; private set; }
    /// <summary>The conversations for the current solution scope. Starts as one empty placeholder so the property
    /// is always usable; <see cref="LoadSessionsAsync"/> replaces it with the file read on a worker thread before
    /// the package publishes its services.</summary>
    internal ChatSessionDocument Sessions { get; private set; } = EmptyDocument();
    /// <summary>What each model has cost across every conversation on this machine. Global rather than scoped
    /// with the conversations: a model is configured once for the whole IDE, so a total that reset when the user
    /// opened a different solution would answer a different question than "how much has this model used".</summary>
    internal UsageLedger Usage { get; }
    /// <summary>Every MCP server's connection and the tool list offered with a request. Owned here because the
    /// connections outlive a turn: a server discovered by one message is reused by the next.</summary>
    internal McpClient Mcp { get; }
    /// <summary>The discovered skills. Owned here because the list is shared by the chat's menu, the Dashboard and
    /// every turn, and its cache is only useful if those three read the same instance.</summary>
    internal SkillRegistry Skills { get; } = new SkillRegistry();
    /// <summary>The shells a conversation has started and not stopped. Owned here because a shell outlives the tool
    /// call that started it — that is the whole point of starting a server — and outlives the turn as well, so the
    /// next message can still test what the last one brought up. Each shell remembers the conversation it belongs
    /// to, so a notice about one ending is not delivered to a chat that never started it.</summary>
    internal BackgroundShells Shells { get; } = new BackgroundShells();
    /// <summary>The browser the agent drives. Owned here rather than by the window because the session outlives a turn
    /// and a conversation: the profile is the sign-in, and a chat that swapped it for another window's would lose it.
    /// The session also owns the page bridge that saves a submitted login form into the DPAPI store beside the profile
    /// and fills it on the same origin later. Nothing starts until a browser tool is called, and disposing this drops
    /// the socket, never the window.</summary>
    internal BrowserSession Browser { get; } = new BrowserSession();
    internal event EventHandler? ModelsChanged;
    internal event EventHandler? SessionsChanged;
    internal event EventHandler? UsageChanged;
    /// <summary>Raised after a save, because the window's MCP chip is drawn from the settings and a server added,
    /// turned off or imported in the Dashboard has to change it without waiting for the next turn.</summary>
    internal event EventHandler? SettingsChanged;
    internal ExtensionServices(AsyncPackage package)
    {
        _package = package;
        Settings = _store.Load();
        NormalizeSkillSettings(Settings);
        _sessionWriter.Failed += (_, ex) => Log("Chat session could not be saved: " + ex.Message);
        Usage = new UsageLedger();
        Mcp = new McpClient();
        // The dashboard's log panel keeps the full ring; the output pane gets the entries that describe a problem,
        // so a server that fails while the user is not looking still leaves a trace where they already look.
        Mcp.Logged += (server, entry) =>
        {
            if (entry.Level == "error" || entry.Level == "warning")
                Log("MCP · " + server.Name + ": " + entry.Message);
        };
        // A run file holds resolved secrets, so one left behind by a crash must not live forever. Sweeping at startup
        // is enough: a file is normally deleted in the Claude turn's finally.
        try
        {
            var swept = McpClaudeConfig.SweepStale(TimeSpan.FromDays(1));
            if (swept > 0) Log("Removed " + swept + " stale MCP configuration file(s).");
        }
        catch (Exception ex) { Log("Stale MCP configuration files could not be swept: " + ex.Message); }
    }

    private static ChatSessionDocument EmptyDocument()
    {
        var session = ChatSessionStore.NewSession();
        return new ChatSessionDocument { ActiveSessionId = session.Id, Sessions = new List<ChatSessionState> { session } };
    }

    /// <summary>Reads this machine's stored conversations and seeds the token ledger, both off the UI thread. A
    /// scoped conversation file is several megabytes once it holds a few long turns, and doing this in the package's
    /// constructor was blocking Visual Studio while it started.</summary>
    internal async Task LoadSessionsAsync(CancellationToken token = default)
    {
        var store = SessionStore;
        var loaded = await Task.Run(() =>
        {
            var sessions = store.Load();
            // Seeded once from what is already on disk: a conversation written before the ledger existed still kept
            // its turns' usage, and a new build that showed zero would look as if those turns had been free.
            var all = ChatSessionStore.LoadAllSaved();
            return new KeyValuePair<ChatSessionDocument, List<ChatSessionDocument>>(sessions, all);
        }, token).ConfigureAwait(false);
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        Sessions = loaded.Key;
        if (Usage.Seed(loaded.Value.SelectMany(d => d.Sessions)))
        {
            try { Usage.Save(); }
            catch (Exception ex) { Log("Token usage ledger could not be written: " + ex.Message); }
        }
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Switches the conversation document to the solution currently open in Visual Studio. The full solution
    /// path is used only to derive a stable local filename; it is never written into the conversation file. The file
    /// is read and normalized on a worker thread, because it can hold several megabytes of long turns and opening a
    /// solution must not freeze Visual Studio.</summary>
    internal async Task RefreshSessionScopeAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var dte = (DTE?)await _package.GetServiceAsync(typeof(DTE));
        var scope = dte?.Solution?.FullName ?? "";
        if (string.Equals(scope, _sessionScope, StringComparison.OrdinalIgnoreCase)) return;
        // Persist the state the outgoing conversation had at the switch, then drain the writer before reading the
        // incoming scope. Both happen while SessionStore is still the old one: a pending snapshot belongs to that
        // file, and switching back before a background write landed must not read the older copy from disk.
        SaveSessions();
        _sessionScope = scope;
        if (!await FlushSessionWritesAsync(scope).ConfigureAwait(true)) return;
        var store = new ChatSessionStore(ChatSessionStore.ScopedPath(scope));
        var document = await Task.Run(() => store.Load()).ConfigureAwait(false);
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        // Another scope switch may have started while this read was in flight; the newer one owns the document.
        if (!string.Equals(scope, _sessionScope, StringComparison.OrdinalIgnoreCase)) return;
        // A save raised while the new scope was loading still carries the old document and store. Drain it before
        // swapping, so the writer cannot pair that snapshot with the new file or overwrite the old scope's save.
        if (!await FlushSessionWritesAsync(scope).ConfigureAwait(true)) return;
        SessionStore = store;
        Sessions = document;
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Waits for queued conversation writes to finish, returning to the UI thread between waits so a
    /// save raised while a slow write is in flight is seen and drained as well. Returns false when another scope
    /// switch has taken ownership while waiting; the caller then leaves the document to that switch.</summary>
    private async Task<bool> FlushSessionWritesAsync(string scope)
    {
        while (true)
        {
            var pending = _sessionWriter.FlushAsync();
            if (pending.IsCompleted) return string.Equals(scope, _sessionScope, StringComparison.OrdinalIgnoreCase);
            await pending.ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!string.Equals(scope, _sessionScope, StringComparison.OrdinalIgnoreCase)) return false;
        }
    }
    internal IReadOnlyList<ModelInfo> Models => Catalog.GetAll(Settings.Servers.Where(s => s.Enabled).Select(s => s.Id)).Where(m => !Settings.DisabledModelKeys.Contains(m.Key)).ToList();
    /// <summary>The last raw round trip, for the chat's copy commands.</summary>
    internal HttpExchange? LastExchange => _client.LastExchange;
    /// <summary>The last call's token counts, or null when that server did not report any.</summary>
    internal TokenUsage? LastUsage => _client.LastUsage;
    internal void ApplyOptions()
    {
        var o = (LiteLlmOptionsPage)_package.GetDialogPage(typeof(LiteLlmOptionsPage));
        // The old 8192 default was written by every save. Move that one value to automatic (the model's own
        // output limit) once; a number chosen afterwards, including 8192, is kept by the marker.
        var maxTokens = OutputBudget.Upgrade(o.MaxTokens, Settings.MaxTokensUpgraded);
        if (maxTokens != o.MaxTokens)
        {
            o.MaxTokens = maxTokens;
            try { o.SaveSettingsToStorage(); } catch { }
        }
        Settings.MaxTokens = OutputBudget.Normalize(maxTokens);
        Settings.MaxTokensUpgraded = true;
        Settings.RequestTimeoutSeconds = o.RequestTimeoutSeconds; Settings.StreamResumeAttempts = o.StreamResumeAttempts; Settings.EnableStreaming = o.EnableStreaming; Settings.Temperature = o.Temperature; Settings.ShowReasoning = o.ShowReasoning; Settings.EnableToolCalling = o.EnableToolCalling; Settings.PermissionMode = o.PermissionMode; Settings.LoggingLevel = o.LoggingLevel;
        Settings.EnableFileEditing = o.EnableFileEditing; Settings.ConfirmEachEdit = o.ConfirmEachEdit; Settings.VerifyBuildAfterEdits = o.VerifyBuildAfterEdits;
        Settings.EnableTerminalTools = o.EnableTerminalTools; Settings.ConfirmEachCommand = o.ConfirmEachCommand; Settings.CommandTimeoutSeconds = o.CommandTimeoutSeconds;
        Settings.RtkOutputMode = o.RtkOutputMode;
        Settings.FallbackContextTokens = o.FallbackContextTokens;
        Settings.ModelContextOverrides = o.ModelContextOverrides;
        Settings.AutoCompaction = o.AutoCompaction;
        // A hand-edited or out-of-range value is clamped here, at the one place the options become settings, so
        // neither a zeroed tail nor a buffer wider than the window can reach the loop.
        Settings.CompactionKeepTokens = Math.Max(0, Math.Min(o.CompactionKeepTokens, 200000));
        Settings.CompactionBufferTokens = Math.Max(0, o.CompactionBufferTokens);
        // The tests check is offered even when the build check is off; it simply never runs, because it runs
        // only against assemblies a passing build has just produced. Reading the value in either way is what
        // keeps the dialog's state and the saved state the same thing.
        Settings.VerifyTestsAfterEdits = o.VerifyTestsAfterEdits;
        Settings.ClaudeExecutable = o.ClaudeExecutable; Settings.ClaudeAllowedTools = o.ClaudeAllowedTools; Settings.ClaudeDisallowedTools = o.ClaudeDisallowedTools;
        // Miss this line and the value lives only in the options dialog: the next save writes the loaded
        // settings back over it and the setting silently reverts.
        Settings.UtilityModelKey = o.UtilityModelKey;
        // The global MCP switches only. Settings.McpServers is written by the Dashboard and deliberately left
        // alone here: applying options must not replace the server list with an empty one.
        Settings.EnableMcp = o.EnableMcp; Settings.McpAutoApproveReadOnly = o.McpAutoApproveReadOnly;
        Settings.McpAllowSampling = o.McpAllowSampling; Settings.McpAllowElicitation = o.McpAllowElicitation;
        Settings.McpAllowRoots = o.McpAllowRoots; Settings.McpConnectTimeoutSeconds = o.McpConnectTimeoutSeconds;
        Settings.McpToolTimeoutSeconds = o.McpToolTimeoutSeconds;
        // The automatic MCP offer used to stop at sixteen tools, and both copies of that number still say sixteen
        // for anyone who has ever saved: the options page keeps its own copy and settings.json the one every save
        // wrote. Sixteen out of a real server's sixty-five is the alphabetical first sixteen, which is the bug —
        // the tools a question actually needs were never in the request. The page is corrected and written back, so
        // the next launch does not read the old default again; the marker in settings.json is what makes this a
        // move rather than an override, and a sixteen chosen after it is kept.
        var toolsPerTurn = McpToolCap.Upgrade(o.McpMaxToolsPerTurn, Settings.McpToolsPerTurnUpgraded);
        if (toolsPerTurn != o.McpMaxToolsPerTurn)
        {
            o.McpMaxToolsPerTurn = toolsPerTurn;
            try { o.SaveSettingsToStorage(); } catch { }
        }
        Settings.McpMaxToolsPerTurn = McpToolCap.Normalize(toolsPerTurn);
        Settings.McpToolsPerTurnUpgraded = true;
        Settings.McpToolsOnlyWhenMentioned = o.McpToolsOnlyWhenMentioned;
        Settings.McpLogLevel = o.McpLogLevel; Settings.McpStrictClaudeConfig = o.McpStrictClaudeConfig;
        // The old option was a hard budget, and every save wrote it down. It is lifted once to the opencode
        // default of no limit; a wrap-up point chosen afterwards is kept because the marker says the move is done.
        var toolRounds = ToolRoundLimit.Upgrade(o.MaxToolRounds, Settings.ToolRoundsUpgraded);
        if (toolRounds != o.MaxToolRounds)
        {
            o.MaxToolRounds = toolRounds;
            try { o.SaveSettingsToStorage(); } catch { }
        }
        Settings.MaxToolRounds = ToolRoundLimit.Clamp(toolRounds);
        Settings.ToolRoundsUpgraded = true;
    }
    internal void Save() { ApplyOptions(); _store.Save(Settings); SettingsChanged?.Invoke(this, EventArgs.Empty); }
    /// <summary>Saves the conversation document off the UI thread. The live document gets only the cheap
    /// document-level normalization; per-session clipping, JSON serialization and the file replace run on the
    /// writer's background worker against a snapshot, so a long turn's per-round save no longer blocks the window.
    /// This deliberately does not raise <see cref="SessionsChanged"/>: an ordinary save must not rebuild the history
    /// list or marshal a dispatcher call. Structural changes (new, delete, switch, import, scope) raise it once.</summary>
    internal void SaveSessions()
    {
        ChatSessionStore.NormalizeDocument(Sessions);
        _sessionWriter.Enqueue(SessionStore, ChatSessionStore.Snapshot(Sessions));
    }

    private void SaveSessionsAndNotify()
    {
        SaveSessions();
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void NormalizeSkillSettings(UserSettings settings)
    {
        settings.DisabledSkillPaths = (settings.DisabledSkillPaths ?? new List<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.SkillsPersonalDirectory ??= "";
        if (string.IsNullOrWhiteSpace(settings.SkillsProjectDirectory))
            settings.SkillsProjectDirectory = SkillLocations.DefaultProjectDirectory;
        settings.SkillMaxPerRequest = SkillLimits.Clamp(settings.SkillMaxPerRequest);
    }

    internal SkillDiscoveryOptions SkillOptions(string? solutionRoot) =>
        SkillDiscoveryOptions.FromSettings(Settings, solutionRoot);

    /// <summary>Scans the configured directories. The registry caches by a signature of every SKILL.md's path,
    /// length and last-write time, so calling this before a turn or a menu is cheap when nothing changed.</summary>
    internal SkillRegistrySnapshot PrepareSkills(string? solutionRoot, CancellationToken token = default) =>
        Skills.Refresh(SkillOptions(solutionRoot), token);

    internal Task<SkillRegistrySnapshot> PrepareSkillsAsync(string? solutionRoot, CancellationToken token = default) =>
        Skills.RefreshAsync(SkillOptions(solutionRoot), token);
    /// <summary>Adds a finished turn's server-reported usage to the per-model ledger. A failed write is logged and
    /// not thrown: the turn is over, its transcript row is already drawn, and losing the receipt for one turn must
    /// not become a failed conversation. The event is raised either way, because the in-memory total did change.</summary>
    internal void RecordUsage(string modelKey, TokenUsage? usage)
    {
        if (usage == null || !usage.Any) return;
        Usage.Record(modelKey, usage, DateTime.UtcNow);
        try { Usage.Save(); }
        catch (Exception ex) { Log("Token usage ledger could not be written: " + ex.Message); }
        UsageChanged?.Invoke(this, EventArgs.Empty);
    }
    internal ChatSessionState ActiveSession => Sessions.Sessions.First(s => s.Id == Sessions.ActiveSessionId);
    /// <summary>The folders the active conversation may read and change: the solution, plus whatever the user
    /// added to this chat. Built on demand rather than stored, because the solution is read from the environment
    /// and the extras belong to the session — a cached one would answer for the wrong conversation after a switch.</summary>
    internal Workspace WorkspaceFor(string? solutionRoot) => new Workspace(solutionRoot, ActiveSession?.ExtraRoots);
    internal void ActivateSession(Guid id)
    {
        if (!Sessions.Sessions.Any(s => s.Id == id)) return;
        Sessions.ActiveSessionId = id; Sessions.Sessions.First(s => s.Id == id).UpdatedUtc = DateTime.UtcNow; SaveSessionsAndNotify();
    }
    internal ChatSessionState NewSession()
    {
        var session = ChatSessionStore.NewSession(); Sessions.Sessions.Insert(0, session); Sessions.ActiveSessionId = session.Id; SaveSessionsAndNotify(); return session;
    }
    /// <summary>Deletes a conversation and moves the active pointer off it. Saving notifies <see cref="SessionsChanged"/>,
    /// so the chat's history list is rebuilt from the document rather than patched, and the pointer it lands on is the
    /// one the chat then renders.</summary>
    internal void DeleteSession(Guid id) { ChatSessionStore.Delete(Sessions, id); SaveSessionsAndNotify(); }
    /// <summary>Deletes every conversation in the current solution scope and leaves one fresh empty chat.</summary>
    internal void DeleteAllSessions() { ChatSessionStore.DeleteAll(Sessions); SaveSessionsAndNotify(); }
    /// <summary>Merges a conversation export into the current solution's document. When something changed, the
    /// newest imported conversation becomes active so the chat shows the result the user just asked for; unchanged
    /// files leave the pointer and the document alone.</summary>
    internal SessionImportResult ImportSessions(string json)
    {
        var result = SessionTransfer.Import(Sessions, json);
        if (!result.HasChanges) return result;
        var newest = result.ImportedIds
            .Select(id => Sessions.Sessions.FirstOrDefault(session => session.Id == id))
            .Where(session => session != null)
            .OrderByDescending(session => session!.UpdatedUtc)
            .FirstOrDefault();
        if (newest != null) Sessions.ActiveSessionId = newest.Id;
        SaveSessionsAndNotify();
        return result;
    }
    internal async Task RefreshAsync(CancellationToken token)
    {
        foreach (var server in Settings.Servers.Where(x => x.Enabled))
            try { Log("Discovering models from " + server.Name); Catalog.Put(server.Id, await _client.GetModelsAsync(server, Settings.RequestTimeoutSeconds, token)); Log("Model discovery succeeded: " + server.Name); }
            catch (Exception ex) { Log("Model discovery failed for " + server.Name + ": " + ex.Message); }
        ModelsChanged?.Invoke(this, EventArgs.Empty); await UpdateStatusAsync();
    }
    internal async Task TestAsync(ServerConfiguration server, CancellationToken token) { Catalog.Put(server.Id, await _client.GetModelsAsync(server, Settings.RequestTimeoutSeconds, token)); ModelsChanged?.Invoke(this, EventArgs.Empty); await UpdateStatusAsync(); }
    /// <summary>The tools the agent is offered, and the instructions that go with them. Tool calling off means no tools
    /// at all; file editing off keeps the read tools but drops the writing ones, and the instructions stop promising
    /// an edit tool that is not there — which is what stops the model printing a diff and calling it done.</summary>
    internal IReadOnlyList<ToolDefinition> Tools => ToolsFor(null);

    /// <param name="mcpTools">Null offers the live snapshot, which is what a turn that selected nothing gets. A
    /// non-null list — including an empty one — is offered instead, so a narrowed turn sends exactly the tools the
    /// user selected and nothing else. The built-in tools are never narrowed.</param>
    internal IReadOnlyList<ToolDefinition> ToolsFor(IReadOnlyList<ToolDefinition>? mcpTools, bool skillTools = false)
    {
        if (!Settings.EnableToolCalling) return Array.Empty<ToolDefinition>();
        IEnumerable<ToolDefinition> tools = ContextTools.Definitions;
        tools = tools.Concat(new[] { AgentPlanTool.Definition });
        if (Settings.EnableFileEditing) tools = tools.Concat(EditTools.Definitions);
        if (Settings.EnableTerminalTools) tools = tools.Concat(TerminalTools.Definitions).Concat(new[] { GitTools.Definition, GlabTools.Definition, BrowserTools.Definition });
        // Read per request from the snapshot the turn prepared: a tools/list_changed that arrives between
        // rounds is offered on the next one, and the reverse map dispatch uses is replaced with it. A narrowed
        // turn pins its own list instead, because the selection was resolved against the snapshot it prepared.
        if (Settings.EnableMcp) tools = tools.Concat(mcpTools ?? Mcp.ToolDefinitions);
        // Only a turn that prepared a skill plan gets the two skill tools. They are not part of the always-on
        // registry: with skills off, or with no skill discovered, offering load_skill would describe a door with
        // nothing behind it.
        if (Settings.EnableSkills && skillTools) tools = tools.Concat(SkillTools.Definitions);
        return tools.ToList();
    }

    /// <param name="disableTools">The optional wrap-up step of a turn sends no tools at all: the model has to answer
    /// with text, as opencode's maximum-steps step does. The loop still measures and compacts the request; the
    /// provider's own limit is what finally decides whether a request is too large.</param>
    internal Task StreamAsync(ModelInfo model, IReadOnlyList<ChatMessage> messages, Func<StreamUpdate, Task> update, CancellationToken token, IReadOnlyList<ToolDefinition>? mcpTools = null, bool skillTools = false, bool disableTools = false)
    {
        var tools = disableTools ? Array.Empty<ToolDefinition>() : ToolsFor(mcpTools, skillTools);
        var server = Settings.Servers.First(s => s.Id == model.ServerId); Log("Chat request started: " + model.Id + (model.VariantId.Length > 0 ? "#" + model.VariantId : "") + " on " + server.Name);
        return _client.StreamAsync(server, model, messages, Settings, tools, update, token);
    }
    internal async Task<ChatMessage> CompleteAsync(ModelInfo model, IReadOnlyList<ChatMessage> messages, CancellationToken token, IReadOnlyList<ToolDefinition>? mcpTools = null, bool skillTools = false, bool disableTools = false)
    {
        var tools = disableTools ? Array.Empty<ToolDefinition>() : ToolsFor(mcpTools, skillTools);
        return await _client.CompleteAsync(Settings.Servers.First(s => s.Id == model.ServerId), model, messages, Settings, tools, token);
    }

    /// <summary>A call the extension makes on its own behalf rather than one the user asked for: the context
    /// summary. It carries its own settings, because a summary must not be given the session's token budget, and
    /// it is given no tools at all — there is nothing for it to look up, and offering them invites it to try.
    /// It also leaves the recorded exchange alone, so the copy-request command keeps naming the round the user
    /// is looking at.</summary>
    internal Task<ChatMessage> CompleteInternalAsync(ModelInfo model, IReadOnlyList<ChatMessage> messages, UserSettings settings, CancellationToken token) =>
        _client.CompleteAsync(Settings.Servers.First(s => s.Id == model.ServerId), model, messages, settings, null, token, false);
    internal async Task<string> GetSelectionAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var dte = (DTE?)await _package.GetServiceAsync(typeof(DTE)); var selection = dte?.ActiveDocument?.Selection as TextSelection; return selection?.Text ?? "";
    }
    internal void Log(string message)
    {
        _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () => { await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(); var pane = await GetOutputPaneAsync(); pane?.OutputStringThreadSafe("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine); });
    }
    private async Task<IVsOutputWindowPane?> GetOutputPaneAsync() { var output = (IVsOutputWindow?)await _package.GetServiceAsync(typeof(SVsOutputWindow)); if (output == null) return null; var id = PackageGuids.OutputPane; output.CreatePane(ref id, "LiteLLM", 1, 1); output.GetPane(ref id, out var pane); return pane; }
    private async Task UpdateStatusAsync() { await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(); var bar = (IVsStatusbar?)await _package.GetServiceAsync(typeof(SVsStatusbar)); if (bar != null) { var text = Models.Count > 0 ? $"LiteLLM ✓  {Models.Count} models / {Settings.Servers.Count(s => s.Enabled)} servers" : $"LiteLLM ⚠  {Settings.Servers.Count(s => s.Enabled)} servers"; bar.SetText(text); } }
    public void Dispose() { _sessionWriter.Dispose(); Skills.Dispose(); Mcp.Dispose(); Shells.Dispose(); Browser.Dispose(); _client.Dispose(); }
}
internal static class PackageGuids { internal static readonly Guid OutputPane = new Guid("0D30360D-A923-465B-94C4-760E67C28B7A"); }
