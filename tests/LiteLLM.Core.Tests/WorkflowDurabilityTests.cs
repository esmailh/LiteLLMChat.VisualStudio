using System;
using System.IO;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowDurabilityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "workflow-durability-" + Guid.NewGuid().ToString("N"));
    private static WorkflowSnapshot Snapshot() => WorkflowSnapshot.Create(new WorkflowDefinition {
        Goal = "Durability integration", Tasks = { new WorkflowTaskDefinition {
            Id = "a", Title = "Inspect", Instructions = "Inspect", Role = AgentRole.Researcher } } });

    [Fact]
    public void SeparateStoreInstancesRejectStaleUpdates()
    {
        var first = new WorkflowStore(_directory);
        var second = new WorkflowStore(_directory);
        var initial = Snapshot();
        var saved = first.SaveVersioned(initial);
        Assert.Equal(1, saved.Revision);
        Assert.Throws<InvalidOperationException>(() => second.SaveVersioned(initial));
        var next = second.SaveVersioned(saved);
        Assert.Equal(2, next.Revision);
        Assert.Equal(2, new WorkflowStore(_directory).Load(next.Definition.Id)!.Revision);
    }

    [Fact]
    public void LegacyWriterCannotOverwriteVersionedState()
    {
        var store = new WorkflowStore(_directory);
        var saved = store.SaveVersioned(Snapshot());
        Assert.Throws<InvalidOperationException>(() => new WorkflowStore(_directory).Save(saved));
    }

    [Fact]
    public void CorruptPrimaryPreservesLastValidBackupWithoutRepairingDisk()
    {
        var store = new WorkflowStore(_directory);
        var saved = store.SaveVersioned(Snapshot());
        store.SaveVersioned(saved);
        var path = Path.Combine(_directory, saved.Definition.Id + ".json");
        File.WriteAllText(path, "{truncated");
        var restored = new WorkflowStore(_directory).LoadLastValid(saved.Definition.Id, out var backup);
        Assert.True(backup);
        Assert.Equal(1, restored.Revision);
        Assert.Equal("{truncated", File.ReadAllText(path));
        Assert.Throws<InvalidDataException>(() => store.SaveVersioned(restored));
    }

    [Fact]
    public void ExecutionLeaseExcludesSecondOwnerAndCanBeReleased()
    {
        var store = new WorkflowStore(_directory);
        using (store.AcquireExecutionLease("workflow"))
            Assert.Throws<IOException>(() => new WorkflowStore(_directory).AcquireExecutionLease("workflow"));
        using (new WorkflowStore(_directory).AcquireExecutionLease("workflow")) { }
    }

    [Fact]
    public void PartialTemporaryWriteDoesNotReplaceCommittedSnapshot()
    {
        var store = new WorkflowStore(_directory);
        var saved = store.SaveVersioned(Snapshot());
        File.WriteAllText(Path.Combine(_directory, "interrupted.tmp"), "{unfinished");
        var loaded = new WorkflowStore(_directory).Load(saved.Definition.Id)!;
        Assert.Equal(saved.Revision, loaded.Revision);
        Assert.Equal(WorkflowTaskState.Pending, loaded.Tasks[0].State);
    }

    [Fact]
    public void LegacySnapshotCanBeExplicitlyMigratedWithoutChangingTaskState()
    {
        var store = new WorkflowStore(_directory);
        var initial = Snapshot();
        store.Save(initial);
        var migrated = store.SaveVersioned(store.Load(initial.Definition.Id)!);
        Assert.Equal(2, migrated.Version);
        Assert.Equal(WorkflowTaskState.Pending, migrated.Tasks[0].State);
        Assert.Equal(1, migrated.Revision);
    }

    [Fact]
    public void DuplicatePropertiesAreNotAcceptedByLegacyLoad()
    {
        var store = new WorkflowStore(_directory);
        var initial = Snapshot();
        store.Save(initial);
        var path = Path.Combine(_directory, initial.Definition.Id + ".json");
        var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Insert(1, "\"Version\":1,"));
        Assert.Throws<InvalidDataException>(() => store.Load(initial.Definition.Id));
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
