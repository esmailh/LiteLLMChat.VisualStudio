using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class DurableSchedulerIntegrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "durable-scheduler-" + Guid.NewGuid().ToString("N"));
    private sealed class Executor : IWorkflowTaskExecutor
    {
        private readonly Func<TaskExecutionContext, CancellationToken, Task<TaskExecutionResult>> _run;
        public Executor(Func<TaskExecutionContext, CancellationToken, Task<TaskExecutionResult>> run) { _run = run; }
        public Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken token) => _run(context, token);
    }
    private static TaskCompletionSource<bool> Signal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskExecutionResult Success() => new TaskExecutionResult { Summary = "Inspected" };
    private static WorkflowDefinition Definition() => new WorkflowDefinition { Goal = "Durable dependency", Tasks = {
        new WorkflowTaskDefinition { Id = "a", Title = "First", Instructions = "Inspect", Role = AgentRole.Researcher },
        new WorkflowTaskDefinition { Id = "b", Title = "Second", Instructions = "Inspect", Role = AgentRole.Researcher, Dependencies = { "a" } } } };

    [Fact]
    public async Task LargeParentResultIsRehydratedForDependentAndMissingArtifactBlocksRecovery()
    {
        var store = new WorkflowStore(_directory); var definition = Definition();
        foreach (var role in definition.Roles) role.Access = WorkspaceAccess.ReadOnly;
        var snapshot = WorkflowSnapshot.Create(definition); snapshot.WorkspaceRoot = _directory; snapshot.ConversationId = "chat";
        var text = new string('x', 24000);
        using var scheduler = new WorkflowScheduler(snapshot, new Executor((context, token) => {
            if (context.TaskId == "b") Assert.Equal(text, context.DependencyResults["a"].Summary);
            return Task.FromResult(new TaskExecutionResult { Summary = context.TaskId == "a" ? text : "Inspected", Evidence = { "README.md:1" } });
        }), store: store);
        var completed = await scheduler.RunAsync();
        Assert.NotEmpty(completed.Tasks[0].Result!.ArtifactId);
        Assert.True(completed.Tasks[0].Result!.Summary.Length < 2500);
        var artifact = Path.Combine(_directory, definition.Id + ".json.artifacts", completed.Tasks[0].Result!.ArtifactId + ".json");
        File.Delete(artifact);
        Assert.NotEmpty(new WorkflowRecovery(new WorkflowStore(_directory)).Inspect(definition.Id, _directory, "chat").Warning);
    }

    [Fact]
    public async Task StoreRejectsRewritingOrRemovingCompletedAttemptHistory()
    {
        var store = new WorkflowStore(_directory); var definition = Definition();
        using var scheduler = new WorkflowScheduler(definition, new Executor((c, t) => Task.FromResult(Success())), store: store);
        var completed = await scheduler.RunAsync();
        var modified = store.Load(definition.Id)!;
        modified.Tasks[0].History[0].Result!.Summary = "Rewritten result";
        Assert.Throws<InvalidOperationException>(() => store.SaveVersioned(modified));
        modified = store.Load(definition.Id)!; modified.Tasks[0].History.Clear();
        Assert.Throws<InvalidOperationException>(() => store.SaveVersioned(modified));
        modified = store.Load(definition.Id)!; modified.Tasks[0].History[0].AgentId = "different-owner";
        Assert.Throws<InvalidOperationException>(() => store.SaveVersioned(modified));
        Assert.Equal(completed.Revision, store.Load(definition.Id)!.Revision);
        Assert.Equal("Inspected", store.Load(definition.Id)!.Tasks[0].History[0].Result!.Summary);
    }

    [Fact]
    public async Task AdapterMetadataAndCorrelationAreDurableBeforeInvocation()
    {
        var store = new WorkflowStore(_directory); var definition = Definition();
        var options = new WorkflowSchedulerOptions();
        foreach (var task in definition.Tasks) options.ExecutionMetadata[task.Id] = new WorkflowExecutionMetadata { Backend = "ConfiguredBackend", Model = "configured-model", Mode = "ReadOnly" };
        using var scheduler = new WorkflowScheduler(definition, new Executor((context, token) => {
            var disk = store.LoadLastValid(context.WorkflowId, out _);
            var attempt = disk.Tasks.Find(t => t.Id == context.TaskId)!.History[0];
            Assert.Equal(context.ExecutionId, attempt.ExecutionId); Assert.Equal(context.TaskId, attempt.TaskId);
            Assert.Equal(context.WorkflowId, attempt.WorkflowId); Assert.Equal("ConfiguredBackend", attempt.Metadata.Backend);
            Assert.Equal("configured-model", attempt.Metadata.Model); Assert.Equal("ReadOnly", attempt.Metadata.Mode);
            Assert.Equal(context.Role, attempt.Role); Assert.NotEmpty(attempt.CheckpointId);
            if (context.TaskId == "b") Assert.Equal(new[] { "a" }, attempt.ParentTaskIds);
            return Task.FromResult(Success());
        }), options, store);
        Assert.Equal(WorkflowState.Unverified, (await scheduler.RunAsync()).State);
    }

    [Fact]
    public async Task DependentObservesPersistedParentCompletionAndAttempt()
    {
        var definition = Definition();
        var executor = new Executor((context, token) => {
            var disk = new WorkflowStore(_directory).LoadLastValid(definition.Id, out var backup);
            Assert.False(backup);
            if (context.TaskId == "b") {
                Assert.Equal(WorkflowTaskState.Succeeded, disk.Tasks[0].State);
                Assert.Equal(WorkflowAttemptState.Succeeded, disk.Tasks[0].History[0].State);
            }
            Assert.Equal(context.ExecutionId, disk.Tasks.Find(t => t.Id == context.TaskId)!.History[0].ExecutionId);
            return Task.FromResult(Success());
        });
        using var scheduler = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        var completed = await scheduler.RunAsync();
        Assert.Equal(WorkflowState.Unverified, completed.State);
        Assert.Equal(completed.Revision, new WorkflowStore(_directory).Load(definition.Id)!.Revision);
    }

    [Fact]
    public async Task FailedCompletionWriteNeverDispatchesDependentAndRetainsUncertainExecution()
    {
        var definition = Definition();
        var entered = Signal(); var release = Signal();
        int dependentCalls = 0;
        var executor = new Executor(async (context, token) => {
            if (context.TaskId == "b") Interlocked.Increment(ref dependentCalls);
            entered.TrySetResult(true);
            await release.Task;
            return Success();
        });
        using var scheduler = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        var run = scheduler.RunAsync();
        await entered.Task;
        using (var block = new FileStream(Path.Combine(_directory, definition.Id + ".json.write-lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            release.TrySetResult(true);
            await Assert.ThrowsAnyAsync<IOException>(async () => await run);
        }
        Assert.Equal(0, dependentCalls);
        var recovered = new WorkflowStore(_directory).Load(definition.Id)!;
        Assert.Equal(WorkflowTaskState.Interrupted, recovered.Tasks[0].State);
        Assert.Equal(WorkflowAttemptState.Interrupted, recovered.Tasks[0].History[0].State);
        Assert.Equal(WorkflowTaskState.Pending, recovered.Tasks[1].State);
    }

    [Fact]
    public async Task CompetingSchedulerCannotDispatchWhileOwnerRuns()
    {
        var definition = Definition();
        var entered = Signal(); var release = Signal();
        var executor = new Executor(async (context, token) => { entered.TrySetResult(true); await release.Task; return Success(); });
        using var first = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        using var second = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        var run = first.RunAsync();
        await entered.Task;
        await Assert.ThrowsAnyAsync<IOException>(async () => await second.RunAsync());
        release.TrySetResult(true);
        Assert.Equal(WorkflowState.Unverified, (await run).State);
    }

    [Fact]
    public async Task CancellationDrainsActiveExecutionAndSurvivesFreshStore()
    {
        var entered = Signal(); var cancelled = Signal();
        int calls = 0;
        var definition = Definition();
        var executor = new Executor(async (context, token) => {
            Interlocked.Increment(ref calls); entered.TrySetResult(true);
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cancelled.TrySetResult(true); }
            return Success();
        });
        using var scheduler = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        var run = scheduler.RunAsync();
        await entered.Task;
        scheduler.Cancel();
        var result = await run;
        await cancelled.Task;
        Assert.Equal(1, calls);
        Assert.Equal(WorkflowState.Cancelled, result.State);
        var restored = new WorkflowStore(_directory).Load(definition.Id)!;
        Assert.True(restored.CancellationRequested);
        Assert.Equal(WorkflowState.Cancelled, restored.State);
        Assert.All(restored.Tasks, t => Assert.Equal(WorkflowTaskState.Cancelled, t.State));
        Assert.Equal(WorkflowAttemptState.Cancelled, restored.Tasks[0].History[0].State);
    }

    [Fact]
    public async Task PausePersistsBeforeAcknowledgementAndResumePreservesResults()
    {
        var entered = Signal(); var release = Signal();
        int calls = 0;
        var definition = Definition();
        var executor = new Executor(async (context, token) => {
            Interlocked.Increment(ref calls);
            if (context.TaskId == "a") { entered.TrySetResult(true); await release.Task; }
            return Success();
        });
        using var scheduler = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        var run = scheduler.RunAsync(); await entered.Task;
        scheduler.Pause();
        var persisted = new WorkflowStore(_directory).LoadLastValid(definition.Id, out _);
        Assert.Equal(WorkflowState.Paused, persisted.State);
        Assert.Equal(WorkflowTaskState.Pending, persisted.Tasks[1].State);
        Assert.Equal(1, Volatile.Read(ref calls));
        scheduler.Resume(); release.TrySetResult(true);
        Assert.Equal(WorkflowState.Unverified, (await run).State);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RetryAttemptsAreCommittedBeforeNextInvocationAndSurviveRestart()
    {
        var definition = Definition(); definition.Tasks[0].MaxRetries = 1;
        var executor = new Executor((context, token) => {
            var persisted = new WorkflowStore(_directory).LoadLastValid(definition.Id, out _);
            if (context.TaskId == "a" && context.Attempt == 2) {
                Assert.Equal(2, persisted.Tasks[0].History.Count);
                Assert.Equal(WorkflowAttemptState.Failed, persisted.Tasks[0].History[0].State);
                Assert.NotEqual(persisted.Tasks[0].History[0].ExecutionId, context.ExecutionId);
            }
            return Task.FromResult(context.TaskId == "a" && context.Attempt == 1 ?
                TaskExecutionResult.Failure(TaskFailureKind.Transient, "Network failure") : Success());
        });
        using var scheduler = new WorkflowScheduler(definition, executor, store: new WorkflowStore(_directory));
        await scheduler.RunAsync();
        var restored = new WorkflowStore(_directory).Load(definition.Id)!;
        Assert.Equal(2, restored.Tasks[0].History.Count);
        Assert.Equal(WorkflowAttemptState.Succeeded, restored.Tasks[0].History[1].State);
        Assert.Equal(WorkflowTaskState.Succeeded, restored.Tasks[1].State);
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Fact]
    public async Task CancellationDuringPersistedBackoffPreventsNextAttempt()
    {
        var definition = Definition(); definition.Tasks[0].MaxRetries = 1;
        var retry = Signal(); int calls = 0;
        var executor = new Executor((context, token) => {
            Interlocked.Increment(ref calls);
            return Task.FromResult(TaskExecutionResult.Failure(TaskFailureKind.Transient, "Network failure"));
        });
        using var scheduler = new WorkflowScheduler(definition, executor, new WorkflowSchedulerOptions { RetryBackoffMilliseconds = 60000 }, new WorkflowStore(_directory));
        scheduler.RetryIntentCommitted += id => retry.TrySetResult(true);
        var run = scheduler.RunAsync(); await retry.Task;
        scheduler.Cancel();
        Assert.Equal(WorkflowState.Cancelled, (await run).State);
        var restored = new WorkflowStore(_directory).Load(definition.Id)!;
        Assert.Equal(1, calls); Assert.Single(restored.Tasks[0].History);
        Assert.True(restored.CancellationRequested);
        Assert.Equal(WorkflowState.Cancelled, restored.State);
    }
}
