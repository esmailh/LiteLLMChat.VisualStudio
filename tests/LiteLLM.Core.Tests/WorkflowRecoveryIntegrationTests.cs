using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowRecoveryIntegrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "recovery-integration-" + Guid.NewGuid().ToString("N"));
    private sealed class Executor : IWorkflowTaskExecutor
    {
        public int Calls;
        public Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken token)
        { Interlocked.Increment(ref Calls); return Task.FromResult(new TaskExecutionResult { Summary = "Inspected" }); }
    }
    private WorkflowSnapshot Initial()
    {
        Directory.CreateDirectory(_directory);
        var snapshot = WorkflowSnapshot.Create(new WorkflowDefinition { Goal = "Restore", Tasks = {
            new WorkflowTaskDefinition { Id = "a", Title = "Inspect", Instructions = "Inspect", Role = AgentRole.Researcher },
            new WorkflowTaskDefinition { Id = "b", Title = "Follow", Instructions = "Inspect", Role = AgentRole.Researcher, Dependencies = { "a" } } } });
        snapshot.WorkspaceRoot = _directory; snapshot.ConversationId = "chat";
        return snapshot;
    }
    private WorkflowSnapshot Save(WorkflowSnapshot state)
    {
        var store = new WorkflowStore(Path.Combine(_directory, "store"));
        state.CheckpointId = store.CreateCheckpoint(state);
        return store.SaveVersioned(state);
    }
    private WorkflowRecovery Recovery() => new WorkflowRecovery(new WorkflowStore(Path.Combine(_directory, "store")));

    [Fact]
    public async Task RestartAfterCommittedCompletionNeverRepeatsParent()
    {
        var snapshot = Initial();
        snapshot.State = WorkflowState.Running;
        snapshot.Tasks[0].State = WorkflowTaskState.Succeeded;
        snapshot.Tasks[0].Attempts = 1;
        snapshot.Tasks[0].Result = new TaskExecutionResult { Summary = "Persisted parent" };
        snapshot = Save(snapshot);
        var recovery = Recovery();
        var inspection = recovery.Discover(_directory, "chat").Single();
        Assert.Equal(TaskRecoveryClassification.AlreadyCompleted, inspection.Tasks[0].Classification);
        var prepared = recovery.PrepareResume(snapshot.Definition.Id, _directory, "chat", false);
        var executor = new Executor();
        using var scheduler = new WorkflowScheduler(prepared, executor, store: new WorkflowStore(Path.Combine(_directory, "store")));
        var result = await scheduler.RunAsync();
        Assert.Equal(1, executor.Calls);
        Assert.Equal("Persisted parent", result.Tasks[0].Result!.Summary);
        Assert.Equal(WorkflowState.Unverified, result.State);
    }

    [Fact]
    public void InterruptedExecutionRequiresExplicitDecisionAndCancellationSurvivesFreshService()
    {
        var snapshot = Initial(); snapshot.State = WorkflowState.Running;
        snapshot.Tasks[0].State = WorkflowTaskState.Running; snapshot.Tasks[0].Attempts = 1;
        snapshot.Tasks[0].History.Add(new WorkflowAttempt { Number = 1, AgentId = "researcher" });
        snapshot = Save(snapshot);
        var inspection = Recovery().Discover(_directory, "chat").Single();
        Assert.Equal(TaskRecoveryClassification.RequiresReconciliation, inspection.Tasks[0].Classification);
        Assert.Throws<InvalidOperationException>(() => Recovery().PrepareResume(snapshot.Definition.Id, _directory, "chat", false));
        Recovery().Cancel(snapshot.Definition.Id);
        var cancelled = Recovery().Inspect(snapshot.Definition.Id, _directory, "chat");
        Assert.Equal(WorkflowState.Cancelled, cancelled.Snapshot!.State);
        Assert.True(cancelled.Snapshot.CancellationRequested);
        Assert.Throws<InvalidOperationException>(() => Recovery().PrepareResume(snapshot.Definition.Id, _directory, "chat", true));
    }

    [Fact]
    public void MissingCheckpointOrMismatchedWorkspaceNeverAuthorizesResume()
    {
        var saved = Save(Initial());
        Assert.NotEmpty(Recovery().Inspect(saved.Definition.Id, Path.GetTempPath(), "chat").Warning);
        File.Delete(Path.Combine(_directory, "store", saved.Definition.Id + ".json.checkpoints", saved.CheckpointId + ".json"));
        Assert.NotEmpty(Recovery().Inspect(saved.Definition.Id, _directory, "chat").Warning);
        Assert.Throws<InvalidOperationException>(() => Recovery().PrepareResume(saved.Definition.Id, _directory, "chat", true));
    }
    [Fact]
    public async Task ExplicitPermanentFailureRetryPreservesAttemptAndCannotRepeatCompletedTask()
    {
        var snapshot = Initial(); snapshot.Definition.Tasks[0].MaxRetries = 1;
        snapshot.State = WorkflowState.Failed;
        var result = TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Explicit decision required");
        snapshot.Tasks[0].State = WorkflowTaskState.Failed; snapshot.Tasks[0].Attempts = 1; snapshot.Tasks[0].Result = result;
        var attempt = new WorkflowAttempt { Number = 1, AgentId = "researcher", State = WorkflowAttemptState.Failed,
            EndedUtc = DateTime.UtcNow.AddSeconds(1), Result = result };
        snapshot.Tasks[0].History.Add(attempt); snapshot.Tasks[1].State = WorkflowTaskState.Blocked;
        snapshot = Save(snapshot);
        var prepared = Recovery().AuthorizeRetry(snapshot.Definition.Id, "a", _directory, "chat");
        var executor = new Executor();
        using var scheduler = new WorkflowScheduler(prepared, executor, store: new WorkflowStore(Path.Combine(_directory, "store")));
        var completed = await scheduler.RunAsync();
        Assert.Equal(2, completed.Tasks[0].History.Count);
        Assert.Equal(attempt.ExecutionId, completed.Tasks[0].History[0].ExecutionId);
        Assert.Equal(WorkflowAttemptState.Failed, completed.Tasks[0].History[0].State);
        Assert.Equal(WorkflowAttemptState.Succeeded, completed.Tasks[0].History[1].State);
        Assert.Throws<InvalidOperationException>(() => Recovery().AuthorizeRetry(snapshot.Definition.Id, "a", _directory, "chat"));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
