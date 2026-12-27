using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class ChatSessionWriterTests
{
    [Fact]
    public async Task AQueuedBurstIsCoalescedAndTheNewestSnapshotReachesDisk()
    {
        var path = Path.Combine(Path.GetTempPath(), "litellm-writer-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new ChatSessionStore(path);
            using (var writer = new ChatSessionWriter(TimeSpan.FromMilliseconds(200)))
            {
                writer.Enqueue(store, ChatSessionStore.Snapshot(Document("first")));
                await writer.FlushAsync();
                Assert.Equal(1, writer.Writes);

                writer.Enqueue(store, ChatSessionStore.Snapshot(Document("second")));
                writer.Enqueue(store, ChatSessionStore.Snapshot(Document("third")));
                await writer.FlushAsync();

                Assert.Equal(2, writer.Writes);
                Assert.Null(writer.LastError);
                Assert.Equal("third", FirstMessage(store.Load()));
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task AFailedWriteIsReportedAndTheNextSaveStillHappens()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "litellm-block-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(Path.GetTempPath(), "litellm-writer-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(blocker, "not a directory");
        try
        {
            var badStore = new ChatSessionStore(Path.Combine(blocker, "sessions.json"));
            using (var writer = new ChatSessionWriter(TimeSpan.FromMilliseconds(10)))
            {
                Exception? reported = null;
                writer.Failed += (_, ex) => reported = ex;

                writer.Enqueue(badStore, ChatSessionStore.Snapshot(Document("lost")));
                await writer.FlushAsync();
                Assert.NotNull(writer.LastError);
                Assert.NotNull(reported);
                Assert.Equal(0, writer.Writes);

                var goodStore = new ChatSessionStore(path);
                writer.Enqueue(goodStore, ChatSessionStore.Snapshot(Document("recovered")));
                await writer.FlushAsync();
                Assert.Equal(1, writer.Writes);
                Assert.Null(writer.LastError);
                Assert.Equal("recovered", FirstMessage(goodStore.Load()));
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(blocker)) File.Delete(blocker);
        }
    }

    private static ChatSessionDocument Document(string text)
    {
        var session = ChatSessionStore.NewSession();
        session.Turns.Add(new ChatTurnState
        {
            Status = ChatTurnStatus.Complete,
            Messages = new List<ChatMessage> { new ChatMessage { Role = "user", Content = text } }
        });
        return new ChatSessionDocument { ActiveSessionId = session.Id, Sessions = new List<ChatSessionState> { session } };
    }

    private static string FirstMessage(ChatSessionDocument document) =>
        Assert.Single(Assert.Single(Assert.Single(document.Sessions).Turns).Messages).Content;
}
