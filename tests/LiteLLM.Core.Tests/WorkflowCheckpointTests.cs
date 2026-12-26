using System;
using System.IO;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowCheckpointTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "workflow-checkpoint-" + Guid.NewGuid().ToString("N"));
    [Fact]
    public void ImmutableCheckpointsDetectCorruptionAndSelectValidState()
    {
        var store = new WorkflowStore(_directory);
        var state = WorkflowSnapshot.Create(new WorkflowDefinition { Goal = "Checkpoints", Tasks = {
            new WorkflowTaskDefinition { Id = "a", Title = "Inspect", Instructions = "Inspect", Role = AgentRole.Researcher } } });
        var first = store.CreateCheckpoint(state);
        var path = Path.Combine(_directory, state.Definition.Id + ".json.checkpoints", first + ".json");
        var bytes = File.ReadAllBytes(path);
        state.Revision = 1;
        var second = store.CreateCheckpoint(state);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.NotEqual(first, second);
        Assert.Equal(1, store.LatestValidCheckpoint(state.Definition.Id)!.Revision);
        var secondPath = Path.Combine(Path.GetDirectoryName(path)!, second + ".json");
        File.WriteAllText(secondPath, File.ReadAllText(secondPath).Replace("Checkpoints", "Tampered"));
        Assert.Throws<InvalidDataException>(() => store.LoadCheckpoint(state.Definition.Id, second));
        Assert.Equal(0, store.LatestValidCheckpoint(state.Definition.Id)!.Revision);
        Assert.Throws<FileNotFoundException>(() => store.LoadCheckpoint(state.Definition.Id, Guid.NewGuid().ToString("N")));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
