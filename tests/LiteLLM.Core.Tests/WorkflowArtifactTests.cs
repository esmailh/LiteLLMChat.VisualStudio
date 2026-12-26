using System;
using System.IO;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowArtifactTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "workflow-artifact-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LargeOutputIsPublishedSeparatelyAndSurvivesFreshStore()
    {
        var result = new TaskExecutionResult { Summary = new string('x', 24000), Evidence = { "README.md:1" } };
        var compact = new WorkflowStore(root).PersistResult("test", result);
        Assert.NotEmpty(compact.ArtifactId); Assert.True(compact.Summary.Length < 2500);
        Assert.Equal(result.Summary, new WorkflowStore(root).ReadResult("test", compact).Summary);
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "test.json.artifacts"), "*.tmp"));
    }

    [Fact]
    public void MissingCorruptAndUnpublishedArtifactsAreRejected()
    {
        var store = new WorkflowStore(root);
        var compact = store.PersistResult("test", new TaskExecutionResult { Summary = new string('x', 24000) });
        var path = Path.Combine(root, "test.json.artifacts", compact.ArtifactId + ".json");
        File.Move(path, path + ".tmp");
        Assert.Throws<FileNotFoundException>(() => store.ReadResult("test", compact));
        File.Move(path + ".tmp", path); File.AppendAllText(path, "corruption");
        Assert.Throws<InvalidDataException>(() => store.ReadResult("test", compact));
        Assert.Throws<InvalidDataException>(() => store.PersistResult("test", compact));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
