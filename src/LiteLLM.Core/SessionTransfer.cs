using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

/// <summary>What one import did, in counts the chat can say out loud. A file that cannot be read at all sets
/// <see cref="Error"/>; a single damaged conversation inside an otherwise readable file is reported in
/// <see cref="Problems"/> and does not cost the others.</summary>
public sealed class SessionImportResult
{
    public string Error { get; set; } = "";
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int Skipped { get; set; }
    public List<string> Problems { get; } = new List<string>();
    /// <summary>Ids that were added or replaced, newest order preserved from the file. The caller uses this to keep
    /// the active pointer on a conversation the user just imported rather than on an unrelated one.</summary>
    public List<Guid> ImportedIds { get; } = new List<Guid>();
    public int Imported => Added + Updated;
    public bool HasChanges => Added > 0 || Updated > 0;
}

/// <summary>One readable JSON file that carries conversations out of one machine and back into another. The file is
/// plain text by design — it holds the same prompts, replies, tool output and added folders the stored conversation
/// holds — so the save dialog and the status line say so instead of pretending the backup is encrypted.</summary>
public static class SessionTransfer
{
    public const string Format = "litellm-chat-sessions";
    public const int Version = 1;
    /// <summary>An upper bound on what the JSON reader is asked to parse, so a hand-picked file cannot grow the
    /// process without limit. Real exports of one solution stay far below this.</summary>
    public const int MaxImportChars = 32 * 1024 * 1024;
    /// <summary>A solution keeps at most <see cref="ChatStateLimits.MaxSessions"/> chats, but a file made elsewhere
    /// may list more; reading stops at this bound and says so rather than walking an unbounded array.</summary>
    public const int MaxSessionsPerFile = 200;

    private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        MissingMemberHandling = MissingMemberHandling.Ignore,
        NullValueHandling = NullValueHandling.Ignore
    };

    private static JsonSerializer Serializer() => JsonSerializer.Create(Settings);

    public static string Export(IEnumerable<ChatSessionState> sessions, DateTime exportedUtc)
    {
        var ordered = (sessions ?? Enumerable.Empty<ChatSessionState>())
            .Where(session => session != null && session.Id != Guid.Empty)
            .GroupBy(session => session.Id)
            .Select(group => group.OrderByDescending(session => session.UpdatedUtc).First())
            .OrderByDescending(session => session.UpdatedUtc)
            .ThenBy(session => session.Id)
            .ToList();
        var document = new JObject
        {
            ["format"] = Format,
            ["version"] = Version,
            ["exportedUtc"] = exportedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            ["sessions"] = JArray.FromObject(ordered, Serializer())
        };
        return document.ToString(Formatting.Indented) + "\n";
    }

    /// <summary>Reads an export and folds it into <paramref name="document"/>. The imported conversations are run
    /// through <see cref="ChatSessionStore.NormalizeSession"/> before they can join the chat list, and the merge
    /// rules never let an older copy overwrite a newer local one or evict a local conversation to make room.</summary>
    public static SessionImportResult Import(ChatSessionDocument document, string? json)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        var result = new SessionImportResult();
        if (string.IsNullOrWhiteSpace(json)) { result.Error = "The file is empty."; return result; }
        if (json!.Length > MaxImportChars) { result.Error = "The file is too large to import."; return result; }

        JObject root;
        try
        {
            if (!(JToken.Parse(json) is JObject parsed)) { result.Error = "The file is not a conversation export."; return result; }
            root = parsed;
        }
        catch (JsonException ex)
        {
            result.Error = "The file is not valid JSON: " + ex.Message;
            return result;
        }

        var format = root["format"]?.Type == JTokenType.String ? root["format"]!.Value<string>() : "";
        if (!string.Equals(format, Format, StringComparison.Ordinal))
        {
            result.Error = "The file is not a LiteLLM conversation export.";
            return result;
        }
        var version = root["version"]?.Type == JTokenType.Integer ? root["version"]!.Value<int>() : 0;
        if (version < 1) { result.Error = "The export version is missing or invalid."; return result; }
        if (version > Version) { result.Error = "The export was written by a newer version of LiteLLM."; return result; }
        if (!(root["sessions"] is JArray array)) { result.Error = "The file has no conversations list."; return result; }
        if (array.Count == 0) { result.Error = "The file contains no conversations."; return result; }

        var incoming = new List<ChatSessionState>();
        var serializer = Serializer();
        for (var index = 0; index < array.Count; index++)
        {
            if (index >= MaxSessionsPerFile)
            {
                result.Problems.Add("Only the first " + MaxSessionsPerFile + " conversations in the file were read.");
                break;
            }
            try
            {
                var session = array[index].ToObject<ChatSessionState>(serializer);
                if (session == null) { result.Problems.Add("Conversation " + (index + 1) + " is empty."); continue; }
                if (session.Id == Guid.Empty) { result.Problems.Add("Conversation " + (index + 1) + " has no id."); continue; }
                ChatSessionStore.NormalizeSession(session, recoverInterrupted: true);
                incoming.Add(session);
            }
            catch (Exception ex) when (ex is JsonException || ex is FormatException || ex is OverflowException || ex is ArgumentException)
            {
                result.Problems.Add("Conversation " + (index + 1) + " could not be read: " + ex.Message);
            }
        }
        if (incoming.Count == 0)
        {
            result.Error = result.Problems.Count > 0 ? "No conversations could be read from the file." : "The file contains no conversations.";
            return result;
        }

        Merge(document, incoming, result);
        return result;
    }

    /// <summary>The merge rules, separately testable: same id updates only when the imported copy is newer, a new id
    /// is added only while the document has room, and an imported conversation never removes or overrides a local
    /// one by another id. Counts land in <paramref name="result"/>.</summary>
    public static void Merge(ChatSessionDocument document, IEnumerable<ChatSessionState> incoming, SessionImportResult result)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (result == null) throw new ArgumentNullException(nameof(result));
        document.Sessions ??= new List<ChatSessionState>();
        var ordered = (incoming ?? Enumerable.Empty<ChatSessionState>())
            .Where(session => session != null && session.Id != Guid.Empty)
            .GroupBy(session => session.Id)
            .Select(group => group.OrderByDescending(session => session.UpdatedUtc).First())
            .OrderByDescending(session => session.UpdatedUtc)
            .ThenBy(session => session.Id);
        foreach (var session in ordered)
        {
            var index = document.Sessions.FindIndex(existing => existing != null && existing.Id == session.Id);
            if (index >= 0)
            {
                if (session.UpdatedUtc > document.Sessions[index].UpdatedUtc)
                {
                    document.Sessions[index] = session;
                    result.Updated++;
                    result.ImportedIds.Add(session.Id);
                }
                else result.Unchanged++;
                continue;
            }
            if (document.Sessions.Count >= ChatStateLimits.MaxSessions) { result.Skipped++; continue; }
            document.Sessions.Add(session);
            result.Added++;
            result.ImportedIds.Add(session.Id);
        }
    }
}
