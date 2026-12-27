using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace LiteLLM.Core;

public sealed class ChatSessionStore
{
    /// <summary>How many skills one conversation may keep selected. The menu and the turn both respect this
    /// bound, so the stored list cannot be longer than what either of them will use.</summary>
    public const int MaxSelectedSkills = 12;

    private readonly string _path;
    private readonly JsonSerializerSettings _settings = new JsonSerializerSettings
    {
        MissingMemberHandling = MissingMemberHandling.Ignore,
        NullValueHandling = NullValueHandling.Ignore
    };

    public ChatSessionStore(string? path = null)
    {
        _path = path ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteLLM.VisualStudio", "chat-sessions.json");
    }

    public static string ScopedPath(string scope)
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteLLM.VisualStudio", "chat-sessions");
        if (string.IsNullOrWhiteSpace(scope)) return System.IO.Path.Combine(root, "no-solution.json");
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var normalized = scope.Trim().ToUpperInvariant();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            return System.IO.Path.Combine(root, BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant() + ".json");
        }
    }

    public string Path => _path;

    /// <summary>Every conversation document this machine has written: one per solution scope plus the file used
    /// before scoping existed. It exists to seed the token ledger, which is why it reads all of them rather than
    /// the scope that happens to be open. A document that cannot be read is skipped rather than allowed to fail
    /// the scan — a damaged conversation must not hide the healthy ones' totals.</summary>
    public static List<ChatSessionDocument> LoadAllSaved(string? root = null)
    {
        var directory = root ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteLLM.VisualStudio");
        var documents = new List<ChatSessionDocument>();
        try
        {
            var scoped = System.IO.Path.Combine(directory, "chat-sessions");
            if (Directory.Exists(scoped))
                foreach (var file in Directory.GetFiles(scoped, "*.json"))
                    documents.Add(new ChatSessionStore(file).Load());
            var unscoped = System.IO.Path.Combine(directory, "chat-sessions.json");
            if (File.Exists(unscoped)) documents.Add(new ChatSessionStore(unscoped).Load());
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // Whatever was read before the directory refused to enumerate is still usable.
        }
        return documents;
    }

    public ChatSessionDocument Load()
    {
        if (!File.Exists(_path)) return NewDocument();
        try
        {
            var document = JsonConvert.DeserializeObject<ChatSessionDocument>(File.ReadAllText(_path), _settings) ?? NewDocument();
            Normalize(document, recoverInterrupted: true);
            return document;
        }
        catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
        {
            return NewDocument();
        }
    }

    public void Save(ChatSessionDocument document)
    {
        Normalize(document);
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(document, Formatting.Indented, _settings), Encoding.UTF8);
        if (File.Exists(_path)) File.Replace(temporary, _path, null); else File.Move(temporary, _path);
    }

    private static ChatSessionDocument NewDocument()
    {
        var session = NewSession();
        return new ChatSessionDocument { ActiveSessionId = session.Id, Sessions = new List<ChatSessionState> { session } };
    }

    public static ChatSessionState NewSession() => new ChatSessionState { Title = "New chat", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };

    /// <summary>Removes one conversation, and leaves the document in the state the rest of this class already insists
    /// on: the active pointer moves to whatever is left, and deleting the last conversation leaves a fresh empty chat
    /// rather than an empty list. Both of those are <see cref="Normalize"/>'s decisions, so they are asked of it rather
    /// than restated here — a second rule about which conversation is active is a second rule to drift.</summary>
    public static void Delete(ChatSessionDocument document, Guid id)
    {
        document.Sessions.RemoveAll(s => s.Id == id);
        NormalizeDocument(document);
    }

    /// <summary>Clears every conversation for the current solution and leaves the same fresh empty chat deleting
    /// the last one leaves. Like a single delete, the placeholder is NormalizeDocument's decision so the two cannot
    /// drift; the remaining conversations are normalized on the snapshot written to disk rather than here, because
    /// deleting a chat must not walk and copy every other conversation on the UI thread.</summary>
    public static void DeleteAll(ChatSessionDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        document.Sessions = new List<ChatSessionState>();
        document.ActiveSessionId = Guid.Empty;
        NormalizeDocument(document);
    }

    private static void Normalize(ChatSessionDocument document, bool recoverInterrupted = false)
    {
        NormalizeDocument(document);
        foreach (var session in document.Sessions) NormalizeSession(session, recoverInterrupted);
    }

    /// <summary>The cheap document-level half of normalization: version, ordering, the session cap, the active
    /// pointer and the placeholder conversation. It is separated from <see cref="NormalizeSession"/> because the
    /// live document needs only this after an edit (the status list stays in the order the window shows), while
    /// the per-session clipping and message copies belong to the snapshot written on the background thread.</summary>
    public static void NormalizeDocument(ChatSessionDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (document.Version <= 0) document.Version = 1;
        document.Sessions ??= new List<ChatSessionState>();
        document.Sessions = document.Sessions
            .Where(s => s != null)
            .OrderByDescending(s => s.UpdatedUtc)
            .Take(ChatStateLimits.MaxSessions)
            .ToList();
        if (document.Sessions.Count == 0)
        {
            var session = NewSession(); document.Sessions.Add(session); document.ActiveSessionId = session.Id;
        }
        if (!document.Sessions.Any(s => s.Id == document.ActiveSessionId)) document.ActiveSessionId = document.Sessions[0].Id;
    }

    /// <summary>A copy of the document that can be normalized and serialized on another thread without touching
    /// the live conversation objects. Lists are new; the elements that <see cref="NormalizeSession"/> mutates in
    /// place have their own copy, while messages are shared by reference because stored messages are never mutated
    /// after they are added (normalization copies them before clipping). The live document keeps its own state,
    /// so a long turn can no longer be head-sliced underneath the running window by a save.</summary>
    public static ChatSessionDocument Snapshot(ChatSessionDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        var copy = new ChatSessionDocument
        {
            Version = document.Version,
            ActiveSessionId = document.ActiveSessionId
        };
        if (document.Sessions == null) return copy;
        foreach (var session in document.Sessions)
            if (session != null) copy.Sessions.Add(SnapshotSession(session));
        return copy;
    }

    private static ChatSessionState SnapshotSession(ChatSessionState session) => new ChatSessionState
    {
        Version = session.Version,
        Id = session.Id,
        Title = session.Title,
        CreatedUtc = session.CreatedUtc,
        UpdatedUtc = session.UpdatedUtc,
        SelectedModelKey = session.SelectedModelKey,
        IgnoreHistory = session.IgnoreHistory,
        ExecutionBackend = session.ExecutionBackend,
        ClaudeSessionId = session.ClaudeSessionId,
        SelectedSkills = new List<string>(session.SelectedSkills ?? new List<string>()),
        ExtraRoots = new List<string>(session.ExtraRoots ?? new List<string>()),
        McpEveryTurn = session.McpEveryTurn,
        MeasuredPromptTokens = session.MeasuredPromptTokens,
        MeasuredPromptChars = session.MeasuredPromptChars,
        MeasuredPromptModel = session.MeasuredPromptModel,
        Turns = (session.Turns ?? new List<ChatTurnState>()).Where(t => t != null).Select(SnapshotTurn).ToList(),
        Plan = (session.Plan ?? new List<PlanStep>()).Where(step => step != null)
            .Select(step => new PlanStep { Instruction = step.Instruction, TurnId = step.TurnId, Accepted = step.Accepted })
            .ToList()
    };

    private static ChatTurnState SnapshotTurn(ChatTurnState turn) => new ChatTurnState
    {
        Id = turn.Id,
        StartedUtc = turn.StartedUtc,
        CompletedUtc = turn.CompletedUtc,
        Attempt = turn.Attempt,
        ModelKey = turn.ModelKey,
        Status = turn.Status,
        Error = turn.Error,
        Context = new List<ChatContextItem>(turn.Context ?? new List<ChatContextItem>()),
        Messages = new List<ChatMessage>(turn.Messages ?? new List<ChatMessage>()),
        Build = turn.Build == null ? null : new BuildReport
        {
            Errors = turn.Build.Errors,
            Warnings = turn.Build.Warnings,
            Summary = turn.Build.Summary,
            Detail = turn.Build.Detail
        },
        Tests = turn.Tests == null ? null : new BuildReport
        {
            Errors = turn.Tests.Errors,
            Warnings = turn.Tests.Warnings,
            Summary = turn.Tests.Summary,
            Detail = turn.Tests.Detail
        },
        Summaries = new List<CompactionReport>(turn.Summaries ?? new List<CompactionReport>()),
        Compaction = turn.Compaction == null ? null : new CompactionCheckpoint
        {
            Covered = turn.Compaction.Covered,
            Text = turn.Compaction.Text,
            UpdatedUtc = turn.Compaction.UpdatedUtc
        },
        Usage = turn.Usage == null ? null : new TokenUsage
        {
            PromptTokens = turn.Usage.PromptTokens,
            CompletionTokens = turn.Usage.CompletionTokens,
            TotalTokens = turn.Usage.TotalTokens
        },
        AgentPlan = turn.AgentPlan == null ? null : new AgentPlan
        {
            Explanation = turn.AgentPlan.Explanation,
            Steps = (turn.AgentPlan.Steps ?? new List<AgentPlanStep>())
                .Select(step => new AgentPlanStep { Step = step.Step, Status = step.Status }).ToList()
        }
    };

    /// <summary>Bounds one conversation — the same rules a whole stored document goes through, because a session
    /// that arrives from somewhere else (an import file) is exactly as untrusted as one read from disk and
    /// must not reach the chat list unbounded. Public so an import can normalize what it reads without writing it
    /// first and reading it back.</summary>
    public static void NormalizeSession(ChatSessionState session, bool recoverInterrupted = true)
    {
        session.ExecutionBackend = string.Equals(session.ExecutionBackend, "claude", StringComparison.OrdinalIgnoreCase) ? "claude" : "litellm";
        session.ClaudeSessionId = session.ClaudeSessionId ?? "";
        // Selected skill names are the user's choice, kept across a reload. Bounded like every other list in a
        // stored document: a hand-edited file must not make a prompt grow without limit. A name that no longer
        // matches a skill stays here on purpose — the turn reports it, and the user removes it from the chip.
        session.Plan = (session.Plan ?? new List<PlanStep>()).Where(step => step != null).Take(50).ToList();
        foreach (var step in session.Plan) step.Instruction = ChatStateLimits.Clip(step.Instruction ?? "", 4000);
        session.SelectedSkills = (session.SelectedSkills ?? new List<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Where(name => name.Length <= SkillFrontmatter.MaxNameChars)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxSelectedSkills)
            .ToList();
        // Added project folders are a property of the conversation, and each one widens what a tool may read and
        // write. Normalized to the full form the resolver compares against, deduplicated the way Windows compares
        // folders, and capped — a hand-edited file must not turn one conversation into a disk-wide grant. The
        // solution itself is not stored here: it is read from the environment, so adding it would be a second
        // spelling of a root that is already the first one.
        session.ExtraRoots = (session.ExtraRoots ?? new List<string>())
            .Select(Workspace.Normalize)
            .Where(root => root.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(Workspace.MaxExtraRoots)
            .ToList();
        session.Turns ??= new List<ChatTurnState>();
        // Laid out as a row of the history drop-down, so it is shaped as one line here rather than at each place that
        // shows it — including the titles already on disk, which is what repairs a conversation an older build
        // clipped with a marker that carried a line break in it.
        // A title an older build clipped with the transcript helper carries that helper's marker, which is the
        // extension's own note about what it dropped and was never part of anyone's conversation name. Taken off
        // before OneLine rather than after, because the marker opens with the line break that OneLine replaces.
        var title = ChatStateLimits.OneLine((session.Title ?? "").Replace(ChatStateLimits.TruncationMarker, ""), 120);
        session.Title = title.Length == 0 ? "New chat" : title;
        session.Turns = session.Turns
            .Where(t => t != null)
            .OrderBy(t => t.StartedUtc)
            .Skip(Math.Max(0, session.Turns.Count - ChatStateLimits.MaxTurnsPerSession))
            .ToList();
        // The anchor is a size, not an index: a stored document that claims more than this session could
        // possibly hold is dropped rather than used, because the estimate it would produce is a guess in the
        // wrong direction (too small), and too small is the direction that refuses a turn.
        session.MeasuredPromptTokens = Math.Max(0, session.MeasuredPromptTokens);
        session.MeasuredPromptChars = Math.Max(0, session.MeasuredPromptChars);
        session.MeasuredPromptModel ??= "";
        // A checkpoint's boundary is an index into the flattened transcript. A turn head-sliced on the way to
        // disk moves every index after it, and a checkpoint that was trusted anyway would skip messages it
        // never stood for. The text is kept — it is the only record of the sliced-away turns — and the
        // boundary is dropped so the next turn folds the conversation again from its beginning.
        var sliced = false;
        foreach (var turn in session.Turns)
        {
            turn.Messages ??= new List<ChatMessage>();
            turn.Context ??= new List<ChatContextItem>();
            var source = turn.Messages;
            if (source.Count > ChatStateLimits.MaxMessagesPerTurn)
            {
                sliced = true;
                // Keep the newest messages and the user request this turn is answering. A blind head-slice of a
                // long turn can cut the only user message away, leaving a stored conversation that opens on tool
                // results and loses the question it belonged to. The sanitizer afterwards removes a call or
                // result whose partner is no longer in the tail.
                var headIndex = source.FindIndex(m => m != null && m.Role == "user");
                var skip = source.Count - ChatStateLimits.MaxMessagesPerTurn;
                var keepHead = headIndex >= 0 && headIndex < skip;
                if (keepHead) skip++;
                var kept = new List<ChatMessage>(keepHead ? 1 + source.Count - skip : source.Count - skip);
                if (keepHead) kept.Add(ChatStateLimits.CopyMessage(source[headIndex]));
                for (var i = skip; i < source.Count; i++)
                    if (source[i] != null) kept.Add(ChatStateLimits.CopyMessage(source[i]));
                turn.Messages = ChatStateLimits.Sanitize(kept);
            }
            else
            {
                turn.Messages = ChatStateLimits.Sanitize(source.Select(ChatStateLimits.CopyMessage));
            }
            turn.Context = turn.Context.Take(12).Select(c => new ChatContextItem
            {
                Kind = ChatStateLimits.Clip(c.Kind, 80),
                Label = ChatStateLimits.Clip(c.Label, 240),
                Preview = ChatStateLimits.Clip(c.Preview, ChatStateLimits.MaxContextPreviewChars)
            }).ToList();
            // A build log arrives from the Error List, which is unbounded, so it is bounded here the way the
            // context is: the counts and the summary are what the row shows, and the detail only fills the
            // tooltip and the model's note.
            if (turn.Build != null)
            {
                turn.Build.Detail = ChatStateLimits.Clip(turn.Build.Detail ?? "", BuildDiagnostics.MaxDetailChars);
                turn.Build.Summary = ChatStateLimits.OneLine(turn.Build.Summary, 200);
            }
            // A test report arrives from a runner's console output, so it is bounded exactly like the build
            // report it is shaped as — including its failure text, which is a stack trace and can be long.
            if (turn.Tests != null)
            {
                turn.Tests.Detail = ChatStateLimits.Clip(turn.Tests.Detail ?? "", TestDiagnostics.MaxDetailChars);
                turn.Tests.Summary = ChatStateLimits.OneLine(turn.Tests.Summary, 200);
            }
            // Counts come from the server's JSON, which this file does not otherwise trust, and a negative
            // count would render as a total smaller than its parts.
            if (turn.Usage != null)
            {
                turn.Usage.PromptTokens = Math.Max(0, turn.Usage.PromptTokens);
                turn.Usage.CompletionTokens = Math.Max(0, turn.Usage.CompletionTokens);
                turn.Usage.TotalTokens = Math.Max(0, turn.Usage.TotalTokens);
            }
            // Checkpoints and their rows are model output, so they arrive without a size like a build log
            // does, and they are bounded the same way. The row list is capped as well: a turn that compacted
            // more often than this stopped being a conversation and became a loop.
            turn.Summaries ??= new List<CompactionReport>();
            turn.Summaries = turn.Summaries
                .Where(s => s != null)
                .Take(ContextCompaction.MaxPerTurn)
                .Select(s => new CompactionReport
                {
                    Messages = Math.Max(0, s.Messages),
                    Summary = ChatStateLimits.OneLine(s.Summary, 200),
                    // The coverage line is a sentence built from the transcript, so it is bounded like the
                    // label it sits beside rather than trusted at whatever length it was written.
                    Covered = ChatStateLimits.OneLine(s.Covered ?? "", 400),
                    Detail = ChatStateLimits.Clip(s.Detail ?? "", ContextCompaction.MaxSummaryChars),
                    Trigger = ChatStateLimits.OneLine(s.Trigger ?? "", 20)
                })
                .ToList();
            if (turn.Compaction != null)
            {
                turn.Compaction.Text = ChatStateLimits.Clip(turn.Compaction.Text ?? "", ContextCompaction.MaxSummaryChars);
                if (turn.Compaction.Covered < 0) turn.Compaction.Covered = 0;
                // A checkpoint is model output and must not be an empty message at the head of a request.
                if (turn.Compaction.Text.Length == 0) turn.Compaction = null;
            }
            if (recoverInterrupted && (turn.Status == ChatTurnStatus.Pending || turn.Status == ChatTurnStatus.Streaming))
            {
                turn.Status = ChatTurnStatus.Cancelled;
                turn.Error = "The previous Visual Studio session ended while this response was running.";
                turn.CompletedUtc ??= DateTime.UtcNow;
            }
        }
        if (sliced)
            foreach (var turn in session.Turns)
                if (turn.Compaction != null) turn.Compaction.Covered = 0;
    }
}
