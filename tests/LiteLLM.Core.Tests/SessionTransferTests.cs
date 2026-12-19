using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class SessionTransferTests
{
    private static ChatSessionState Session(string title, string prompt, DateTime updatedUtc)
    {
        var session = new ChatSessionState
        {
            Title = title,
            CreatedUtc = updatedUtc.AddMinutes(-1),
            UpdatedUtc = updatedUtc
        };
        var turn = new ChatTurnState { Status = ChatTurnStatus.Complete, StartedUtc = updatedUtc, CompletedUtc = updatedUtc.AddSeconds(5) };
        turn.Messages.Add(new ChatMessage { Role = "user", Content = prompt });
        turn.Messages.Add(new ChatMessage { Role = "assistant", Content = "answer to " + prompt });
        session.Turns.Add(turn);
        return session;
    }

    private static ChatSessionDocument EmptyDocument() => new ChatSessionDocument
    {
        ActiveSessionId = Guid.Empty,
        Sessions = new List<ChatSessionState>()
    };

    [Fact]
    public void ExportThenImportRoundTripsConversationContent()
    {
        var source = Session("Release notes", "hello", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        source.SelectedSkills.Add("release");
        source.ExtraRoots.Add("OtherApp");
        var json = SessionTransfer.Export(new[] { source }, new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));

        Assert.Contains("\"format\": \"litellm-chat-sessions\"", json, StringComparison.Ordinal);
        Assert.Contains("\"version\": 1", json, StringComparison.Ordinal);

        var document = EmptyDocument();
        var result = SessionTransfer.Import(document, json);

        Assert.Equal("", result.Error);
        Assert.Equal(1, result.Added);
        Assert.Equal(0, result.Updated);
        Assert.True(result.HasChanges);
        var imported = Assert.Single(document.Sessions);
        Assert.Equal(source.Id, imported.Id);
        Assert.Equal("Release notes", imported.Title);
        Assert.Equal("hello", imported.Turns[0].Messages[0].Content);
        Assert.Equal("answer to hello", imported.Turns[0].Messages[1].Content);
        Assert.Contains("release", imported.SelectedSkills);
    }

    [Fact]
    public void ImportRejectsEmptyMalformedAndForeignFiles()
    {
        var document = EmptyDocument();

        var empty = SessionTransfer.Import(document, "   ");
        Assert.Contains("empty", empty.Error, StringComparison.OrdinalIgnoreCase);

        var malformed = SessionTransfer.Import(document, "{not json");
        Assert.Contains("not valid JSON", malformed.Error, StringComparison.OrdinalIgnoreCase);

        var foreign = SessionTransfer.Import(document, "{\"format\":\"something-else\",\"version\":1,\"sessions\":[{}]}");
        Assert.Contains("not a LiteLLM conversation export", foreign.Error, StringComparison.OrdinalIgnoreCase);

        var future = SessionTransfer.Import(document, "{\"format\":\"litellm-chat-sessions\",\"version\":999,\"sessions\":[{}]}");
        Assert.Contains("newer version", future.Error, StringComparison.OrdinalIgnoreCase);

        var missingList = SessionTransfer.Import(document, "{\"format\":\"litellm-chat-sessions\",\"version\":1}");
        Assert.Contains("no conversations list", missingList.Error, StringComparison.OrdinalIgnoreCase);

        var emptyList = SessionTransfer.Import(document, "{\"format\":\"litellm-chat-sessions\",\"version\":1,\"sessions\":[]}");
        Assert.Contains("no conversations", emptyList.Error, StringComparison.OrdinalIgnoreCase);

        var tooLarge = SessionTransfer.Import(document, new string('a', SessionTransfer.MaxImportChars + 1));
        Assert.Contains("too large", tooLarge.Error, StringComparison.OrdinalIgnoreCase);

        Assert.Empty(document.Sessions);
    }

    [Fact]
    public void ImportSkipsUnreadableConversationsButKeepsTheRest()
    {
        var good = Session("Kept", "hello", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var json = "{\"format\":\"litellm-chat-sessions\",\"version\":1,\"sessions\":[" +
                   JsonConvert.SerializeObject(good) + ",null,\"not an object\"]}";

        var document = EmptyDocument();
        var result = SessionTransfer.Import(document, json);

        Assert.Equal("", result.Error);
        Assert.Equal(1, result.Added);
        Assert.Equal(2, result.Problems.Count);
        Assert.Equal(good.Id, Assert.Single(document.Sessions).Id);
        Assert.Contains(result.Problems, problem => problem.IndexOf("2", StringComparison.Ordinal) >= 0);
        Assert.Contains(result.Problems, problem => problem.IndexOf("3", StringComparison.Ordinal) >= 0);
    }

    [Fact]
    public void ImportUsesTheNewestCopyWhenTheFileListsTheSameIdTwice()
    {
        var older = Session("Same", "older", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newer = Session("Same", "newer", new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        newer.Id = older.Id;
        var json = "{\"format\":\"litellm-chat-sessions\",\"version\":1,\"sessions\":[" +
                   JsonConvert.SerializeObject(older) + "," + JsonConvert.SerializeObject(newer) + "]}";

        var document = EmptyDocument();
        var result = SessionTransfer.Import(document, json);

        Assert.Equal(1, result.Added);
        Assert.Single(result.ImportedIds);
        Assert.Equal("newer", Assert.Single(document.Sessions).Turns[0].Messages[0].Content);
    }

    [Fact]
    public void ImportUpdatesAnOlderLocalCopyButNeverOverwritesANewerOne()
    {
        var local = Session("Local", "local", new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        var document = new ChatSessionDocument { ActiveSessionId = local.Id };
        document.Sessions.Add(local);

        var olderImport = Session("Old import", "stale", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        olderImport.Id = local.Id;
        var older = SessionTransfer.Import(document, SessionTransfer.Export(new[] { olderImport }, DateTime.UtcNow));
        Assert.Equal(0, older.Updated);
        Assert.Equal(1, older.Unchanged);
        Assert.Equal("local", document.Sessions[0].Turns[0].Messages[0].Content);

        var newerImport = Session("New import", "fresh", new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        newerImport.Id = local.Id;
        var newer = SessionTransfer.Import(document, SessionTransfer.Export(new[] { newerImport }, DateTime.UtcNow));
        Assert.Equal(1, newer.Updated);
        Assert.Equal(0, newer.Added);
        Assert.Equal(newerImport.Id, Assert.Single(document.Sessions).Id);
        Assert.Equal("New import", document.Sessions[0].Title);
        Assert.Equal("fresh", document.Sessions[0].Turns[0].Messages[0].Content);
    }

    [Fact]
    public void ImportRefusesToEvictLocalConversationsPastTheSessionCap()
    {
        var document = new ChatSessionDocument { ActiveSessionId = Guid.Empty };
        for (var i = 0; i < ChatStateLimits.MaxSessions; i++)
        {
            var local = Session("Local " + i, "prompt " + i, new DateTime(2025, 1, 1, 0, i, 0, DateTimeKind.Utc));
            document.Sessions.Add(local);
            if (i == 0) document.ActiveSessionId = local.Id;
        }
        var existingIds = new HashSet<Guid>(document.Sessions.Select(session => session.Id));
        var incoming = Session("Incoming", "new", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var result = SessionTransfer.Import(document, SessionTransfer.Export(new[] { incoming }, DateTime.UtcNow));

        Assert.Equal("", result.Error);
        Assert.Equal(0, result.Added);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(ChatStateLimits.MaxSessions, document.Sessions.Count);
        Assert.All(document.Sessions, session => Assert.Contains(session.Id, existingIds));
    }

    [Fact]
    public void ImportBoundsTheConversationListAndReportsWhatItDropped()
    {
        var many = Enumerable.Range(0, SessionTransfer.MaxSessionsPerFile + 5)
            .Select(i => Session("Chat " + i, "p" + i, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i)))
            .ToList();
        var document = EmptyDocument();

        var result = SessionTransfer.Import(document, SessionTransfer.Export(many, DateTime.UtcNow));

        Assert.Equal("", result.Error);
        Assert.Equal(ChatStateLimits.MaxSessions, result.Added);
        Assert.Equal(SessionTransfer.MaxSessionsPerFile - ChatStateLimits.MaxSessions, result.Skipped);
        Assert.Contains(result.Problems, problem => problem.IndexOf(SessionTransfer.MaxSessionsPerFile.ToString(), StringComparison.Ordinal) >= 0);
    }

    [Fact]
    public void ImportNormalizesAnUntrustedConversationBeforeStoringIt()
    {
        var session = Session("bad", "hello", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        session.Title = "line one\nline two" + new string('x', 300);
        session.Turns[0].Status = ChatTurnStatus.Streaming;
        session.Turns[0].CompletedUtc = null;
        var json = "{\"format\":\"litellm-chat-sessions\",\"version\":1,\"sessions\":[" + JsonConvert.SerializeObject(session) + "]}";

        var document = EmptyDocument();
        var result = SessionTransfer.Import(document, json);

        Assert.Equal("", result.Error);
        var imported = Assert.Single(document.Sessions);
        Assert.True(imported.Title.Length <= 121);
        Assert.StartsWith("line one line two", imported.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", imported.Title);
        Assert.Equal(ChatTurnStatus.Cancelled, imported.Turns[0].Status);
        Assert.NotNull(imported.Turns[0].CompletedUtc);
    }

    [Fact]
    public void DeleteAllLeavesOneFreshEmptyConversationAndMovesTheActivePointer()
    {
        var document = new ChatSessionDocument();
        var first = Session("One", "first", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var second = Session("Two", "second", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        document.Sessions.Add(first);
        document.Sessions.Add(second);
        document.ActiveSessionId = second.Id;

        ChatSessionStore.DeleteAll(document);

        var left = Assert.Single(document.Sessions);
        Assert.NotEqual(first.Id, left.Id);
        Assert.NotEqual(second.Id, left.Id);
        Assert.Equal(left.Id, document.ActiveSessionId);
        Assert.False(left.HasMessages);
        Assert.Equal("New chat", left.Title);
        Assert.Empty(left.Turns);
    }

    [Fact]
    public void DeleteAllOnAnEmptyDocumentStillLeavesOneConversation()
    {
        var document = new ChatSessionDocument
        {
            ActiveSessionId = Guid.Empty,
            Sessions = new List<ChatSessionState>()
        };

        ChatSessionStore.DeleteAll(document);

        var left = Assert.Single(document.Sessions);
        Assert.Equal(left.Id, document.ActiveSessionId);
        Assert.Empty(left.Turns);
    }
}
