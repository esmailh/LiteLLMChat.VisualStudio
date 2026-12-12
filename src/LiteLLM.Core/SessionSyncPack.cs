using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

public sealed class SessionSyncPackReport
{
    public int Sessions { get; set; }
    public long Bytes { get; set; }
}

public sealed class SessionSyncPackRead
{
    public List<ChatSessionState> Sessions { get; } = new List<ChatSessionState>();
    /// <summary>Files that could not be read, one sentence each. A damaged conversation is skipped and said out
    /// loud, never allowed to fail the whole pull and never silently dropped.</summary>
    public List<string> Problems { get; } = new List<string>();
}

/// <summary>The shape conversations take in a Git branch: one readable JSON document per chat under
/// <c>sessions/</c>, and one manifest that lists them. One file per conversation is what makes a push reviewable
/// and a pull able to skip a damaged file instead of failing on the whole branch.</summary>
public static class SessionSyncPack
{
    public const string FolderName = "sessions";
    public const string ManifestName = "sessions.json";
    public const string Format = "litellm-chat-sessions";

    private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        MissingMemberHandling = MissingMemberHandling.Ignore,
        NullValueHandling = NullValueHandling.Ignore
    };

    /// <summary>The branch a push creates when the user did not name one. Local time, second precision, because two
    /// pushes in the same minute would otherwise collide on a branch that already exists.</summary>
    public static string DefaultBranch(DateTime localNow) =>
        "sessions/" + localNow.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);

    /// <summary>git check-ref-format's rules that matter here, restated so an invalid name is refused before a
    /// process is started. Anything this accepts is also accepted by Git; it deliberately refuses <c>HEAD</c>, which
    /// Git would resolve as a revision rather than a branch.</summary>
    public static bool IsValidBranchName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Length > 200) return false;
        if (name.Equals("HEAD", StringComparison.OrdinalIgnoreCase) || name == "@") return false;
        if (name.StartsWith("-", StringComparison.Ordinal)) return false;
        if (name.StartsWith("/", StringComparison.Ordinal)) return false;
        if (name.EndsWith("/", StringComparison.Ordinal) || name.EndsWith(".", StringComparison.Ordinal)) return false;
        if (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.IndexOf("..", StringComparison.Ordinal) >= 0 || name.IndexOf("//", StringComparison.Ordinal) >= 0) return false;
        if (name.IndexOf("@{", StringComparison.Ordinal) >= 0) return false;
        if (name.IndexOf('\\') >= 0) return false;
        foreach (var c in name)
            if (c < 0x20 || c == 0x7f || " ~^:?*[".IndexOf(c) >= 0) return false;
        foreach (var part in name.Split('/'))
            if (part.Length == 0 || part[0] == '.' || part.EndsWith(".", StringComparison.Ordinal) ||
                part.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Writes the pack, replacing whatever the previous push wrote. Only these two paths are touched, so a
    /// branch that also holds other files keeps them.</summary>
    public static SessionSyncPackReport Write(string root, IEnumerable<ChatSessionState> sessions, DateTime generatedUtc)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        var folder = Path.Combine(root, FolderName);
        Directory.CreateDirectory(folder);
        foreach (var stale in Directory.GetFiles(folder, "*.json")) File.Delete(stale);

        var ordered = (sessions ?? Enumerable.Empty<ChatSessionState>())
            .Where(session => session != null && session.Id != Guid.Empty)
            .GroupBy(session => session.Id)
            .Select(group => group.OrderByDescending(session => session.UpdatedUtc).First())
            .OrderByDescending(session => session.UpdatedUtc)
            .ThenBy(session => session.Id)
            .ToList();

        var manifest = new JObject
        {
            ["format"] = Format,
            ["version"] = 1,
            ["generatedUtc"] = generatedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            ["sessions"] = new JArray()
        };
        long bytes = 0;
        var entries = (JArray)manifest["sessions"]!;
        foreach (var session in ordered)
        {
            var file = session.Id.ToString("N") + ".json";
            var json = Normalize(JsonConvert.SerializeObject(session, Formatting.Indented, Settings));
            var path = Path.Combine(folder, file);
            File.WriteAllText(path, json + "\n", new UTF8Encoding(false));
            bytes += json.Length;
            entries.Add(new JObject
            {
                ["id"] = session.Id.ToString("D"),
                ["title"] = session.Title,
                ["createdUtc"] = session.CreatedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                ["updatedUtc"] = session.UpdatedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                ["turns"] = session.Turns?.Count ?? 0,
                ["messages"] = session.Turns?.Sum(turn => turn.Messages?.Count ?? 0) ?? 0,
                ["file"] = FolderName + "/" + file
            });
        }
        var manifestText = Normalize(manifest.ToString(Formatting.Indented));
        File.WriteAllText(Path.Combine(root, ManifestName), manifestText + "\n", new UTF8Encoding(false));
        return new SessionSyncPackReport { Sessions = ordered.Count, Bytes = bytes };
    }

    /// <summary>Reads every conversation file, newest first. A file that is not a conversation is reported and
    /// skipped; the manifest is a convenience for a reader, not the authority on what exists.</summary>
    public static SessionSyncPackRead Read(string root)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        var read = new SessionSyncPackRead();
        var folder = Path.Combine(root, FolderName);
        if (!Directory.Exists(folder)) return read;
        foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var session = JsonConvert.DeserializeObject<ChatSessionState>(File.ReadAllText(file), Settings);
                if (session == null) { read.Problems.Add(Path.GetFileName(file) + ": the file is empty."); continue; }
                if (session.Id == Guid.Empty) { read.Problems.Add(Path.GetFileName(file) + ": the conversation has no id."); continue; }
                // Imported text is exactly as untrusted as a local file: bounded here, before it can reach the chat
                // list, and an interrupted turn is read as cancelled rather than left looking alive on another machine.
                ChatSessionStore.NormalizeSession(session, recoverInterrupted: true);
                read.Sessions.Add(session);
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException || ex is FormatException)
            {
                read.Problems.Add(Path.GetFileName(file) + ": " + ex.Message);
            }
        }
        var newest = read.Sessions
            .GroupBy(session => session.Id)
            .Select(group => group.OrderByDescending(session => session.UpdatedUtc).First())
            .OrderByDescending(session => session.UpdatedUtc)
            .ToList();
        read.Sessions.Clear();
        read.Sessions.AddRange(newest);
        return read;
    }

    /// <summary>Folds imported conversations into a local document. Three rules, and each exists to prevent a
    /// particular loss: a conversation never overwrites a newer local copy of itself, a remote conversation never
    /// replaces a different local one, and an import that would exceed what this solution keeps is refused and
    /// counted instead of dropping the oldest local chat on the next save.</summary>
    public static int Merge(ChatSessionDocument document, IReadOnlyList<ChatSessionState> incoming, out int added, out int updated, out int skipped)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        added = 0; updated = 0; skipped = 0;
        document.Sessions ??= new List<ChatSessionState>();
        foreach (var session in (incoming ?? Array.Empty<ChatSessionState>()).Where(s => s != null).OrderByDescending(s => s.UpdatedUtc))
        {
            var index = document.Sessions.FindIndex(existing => existing != null && existing.Id == session.Id);
            if (index >= 0)
            {
                if (session.UpdatedUtc > document.Sessions[index].UpdatedUtc) { document.Sessions[index] = session; updated++; }
                continue;
            }
            if (document.Sessions.Count >= ChatStateLimits.MaxSessions) { skipped++; continue; }
            document.Sessions.Add(session);
            added++;
        }
        return added + updated;
    }

    private static string Normalize(string json) => json.Replace("\r\n", "\n").Replace('\r', '\n');
}
