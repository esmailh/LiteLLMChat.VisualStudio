using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class OrchestrationSchedulerTests
{
    private sealed class Executor : IWorkflowTaskExecutor
    {
        private readonly Func<TaskExecutionContext, CancellationToken, Task<TaskExecutionResult>> _execute;
        public Executor(Func<TaskExecutionContext, CancellationToken, Task<TaskExecutionResult>> execute) { _execute = execute; }
        public Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken cancellationToken) => _execute(context, cancellationToken);
    }

    private static TaskCompletionSource<bool> Signal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskExecutionResult Success(bool verified = false) => new TaskExecutionResult
    {
        Summary = "Completed", Verified = verified, Evidence = verified ? new List<string> { "Verified by the test adapter." } : new List<string>()
    };
    private static WorkflowTaskDefinition Item(string id, AgentRole role = AgentRole.Researcher, params string[] dependencies) =>
        new WorkflowTaskDefinition { Id = id, Title = id, Instructions = "Do " + id, Role = role, Dependencies = dependencies.ToList() };
    private static WorkflowDefinition Workflow(params WorkflowTaskDefinition[] tasks) => new WorkflowDefinition { Goal = "Test bounded work", Tasks = tasks.ToList() };

    [Fact]
    public void ValidatesDagBoundsRolesAndStrictTransitions()
    {
        var workflow = Workflow(Item("a"), Item("b", AgentRole.Planner, "a"));
        workflow.Validate();
        workflow.Tasks[0].Dependencies.Add("b");
        Assert.Throws<ArgumentException>(() => workflow.Validate());
        workflow.Tasks[0].Dependencies.Clear();
        workflow.Tasks[1].Dependencies.Add("missing");
        Assert.Throws<ArgumentException>(() => workflow.Validate());
        workflow.Tasks[1].Dependencies.Remove("missing");
        workflow.Roles.Add(workflow.Roles[0]);
        Assert.Throws<ArgumentException>(() => workflow.Validate());
        Assert.False(WorkflowTransitions.CanTransition(WorkflowTaskState.Succeeded, WorkflowTaskState.Running));
        Assert.False(WorkflowTransitions.CanTransition(WorkflowState.Verified, WorkflowState.Running));
        Assert.True(WorkflowTransitions.CanTransition(WorkflowTaskState.Interrupted, WorkflowTaskState.Pending));
    }

    [Fact]
    public async Task IndependentReadersOverlapAndDependencyGetsIsolatedResults()
    {
        var both = Signal();
        int started = 0;
        using (var scheduler = new WorkflowScheduler(Workflow(Item("a"), Item("b"), Item("c", AgentRole.Planner, "a", "b")),
            new Executor(async (context, token) =>
            {
                if (context.TaskId != "c")
                {
                    if (Interlocked.Increment(ref started) == 2) both.TrySetResult(true);
                    await both.Task;
                }
                else
                {
                    Assert.Equal(2, context.DependencyResults.Count);
                    context.DependencyResults["a"].Summary = "mutated child copy";
                }
                return Success();
            })))
        {
            var result = await scheduler.RunAsync();
            Assert.Equal(WorkflowState.Unverified, result.State);
            Assert.Equal("Completed", result.Tasks.Single(t => t.Id == "a").Result!.Summary);
            Assert.All(result.Tasks, task => Assert.Equal(WorkflowTaskState.Succeeded, task.State));
        }
    }

    [Fact]
    public async Task ConcurrencyLimitIsObservedAndDefinitionIsCopied()
    {
        var firstWave = Signal();
        var release = Signal();
        int started = 0;
        var workflow = Workflow(Item("a"), Item("b"), Item("c"));
        using (var scheduler = new WorkflowScheduler(workflow, new Executor(async (context, token) =>
        {
            if (Interlocked.Increment(ref started) == 2) firstWave.TrySetResult(true);
            await release.Task;
            return Success();
        }), new WorkflowSchedulerOptions { MaxConcurrency = 2 }))
        {
            workflow.Tasks.Clear();
            var run = scheduler.RunAsync();
            await firstWave.Task;
            Assert.Equal(2, Volatile.Read(ref started));
            Assert.Equal(1, scheduler.Snapshot.Tasks.Count(t => t.State == WorkflowTaskState.Pending));
            release.TrySetResult(true);
            Assert.Equal(WorkflowState.Unverified, (await run).State);
        }
    }

    [Fact]
    public async Task WriterExcludesReadersAndOtherWriters()
    {
        var writerStarted = Signal();
        var release = Signal();
        int readers = 0;
        using (var scheduler = new WorkflowScheduler(Workflow(Item("write", AgentRole.Implementer), Item("read"), Item("write2", AgentRole.Documentation)),
            new Executor(async (context, token) =>
            {
                if (context.TaskId == "write")
                {
                    writerStarted.TrySetResult(true);
                    await release.Task;
                    Assert.Equal(0, Volatile.Read(ref readers));
                }
                else Interlocked.Increment(ref readers);
                return Success();
            })))
        {
            var run = scheduler.RunAsync();
            await writerStarted.Task;
            Assert.Equal(2, scheduler.Snapshot.Tasks.Count(t => t.State == WorkflowTaskState.Pending));
            release.TrySetResult(true);
            await run;
            Assert.Equal(2, readers);
        }
    }

    [Fact]
    public async Task PauseStopsDispatchAndResumeContinues()
    {
        var started = Signal();
        var release = Signal();
        using (var scheduler = new WorkflowScheduler(Workflow(Item("a"), Item("b", AgentRole.Planner, "a")),
            new Executor(async (context, token) =>
            {
                if (context.TaskId == "a") { started.TrySetResult(true); await release.Task; }
                return Success();
            })))
        {
            var run = scheduler.RunAsync();
            await started.Task;
            scheduler.Pause();
            release.TrySetResult(true);
            Assert.Equal(WorkflowState.Paused, scheduler.Snapshot.State);
            Assert.Equal(WorkflowTaskState.Pending, scheduler.Snapshot.Tasks[1].State);
            scheduler.Resume();
            Assert.Equal(WorkflowState.Unverified, (await run).State);
            Assert.Throws<InvalidOperationException>(() => scheduler.Resume());
        }
    }

    [Fact]
    public async Task CancelStopsRunningAndPendingWorkWithoutRetry()
    {
        var started = Signal();
        using (var scheduler = new WorkflowScheduler(Workflow(Item("a"), Item("b", AgentRole.Planner, "a")),
            new Executor(async (context, token) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
                return Success();
            })))
        {
            var run = scheduler.RunAsync();
            await started.Task;
            scheduler.Cancel();
            var result = await run;
            Assert.Equal(WorkflowState.Cancelled, result.State);
            Assert.All(result.Tasks, task => Assert.Equal(WorkflowTaskState.Cancelled, task.State));
            Assert.Equal(0, result.Tasks[1].Attempts);
        }
    }

    [Theory]
    [InlineData(TaskFailureKind.Transient, 3)]
    [InlineData(TaskFailureKind.Permanent, 1)]
    [InlineData(TaskFailureKind.Timeout, 1)]
    [InlineData(TaskFailureKind.Validation, 1)]
    public async Task OnlyTypedTransientFailuresRetry(TaskFailureKind failure, int attempts)
    {
        var task = Item("a");
        task.MaxRetries = 2;
        using (var scheduler = new WorkflowScheduler(Workflow(task), new Executor((context, token) =>
            Task.FromResult(TaskExecutionResult.Failure(failure, "Expected failure")))))
        {
            var result = await scheduler.RunAsync();
            Assert.Equal(WorkflowState.Failed, result.State);
            Assert.Equal(attempts, result.Tasks[0].Attempts);
        }
    }

    [Fact]
    public async Task ReverseOrderedBlockedDescendantsDoNotDeadlock()
    {
        using (var scheduler = new WorkflowScheduler(Workflow(Item("c", AgentRole.Planner, "b"), Item("b", AgentRole.Reviewer, "a"), Item("a")),
            new Executor((context, token) => Task.FromResult(TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Failure")))))
        {
            var result = await scheduler.RunAsync();
            Assert.Equal(WorkflowState.Failed, result.State);
            Assert.Equal(WorkflowTaskState.Blocked, result.Tasks[0].State);
            Assert.Equal(WorkflowTaskState.Blocked, result.Tasks[1].State);
            Assert.Equal(0, result.Tasks[0].Attempts);
        }
    }

    [Fact]
    public async Task VerifiedRequiresExplicitVerificationTaskAndEvidence()
    {
        var task = Item("verify", AgentRole.Tester);
        task.RequiresVerification = true;
        using (var scheduler = new WorkflowScheduler(Workflow(task), new Executor((context, token) => Task.FromResult(Success(true)))))
            Assert.Equal(WorkflowState.Verified, (await scheduler.RunAsync()).State);
        var invalid = Success();
        invalid.Verified = true;
        Assert.Throws<ArgumentException>(() => invalid.Validate());
        using (var scheduler = new WorkflowScheduler(Workflow(task), new Executor((context, token) => Task.FromResult(invalid))))
        {
            var result = await scheduler.RunAsync();
            Assert.Equal(TaskFailureKind.Validation, result.Tasks[0].Result!.FailureKind);
            Assert.Equal(WorkflowState.Failed, result.State);
        }
    }

    [Fact]
    public async Task ThrownFailuresNeverRetryAndIndependentWorkStillCompletes()
    {
        var failed = Item("a");
        failed.MaxRetries = 3;
        using (var scheduler = new WorkflowScheduler(Workflow(failed, Item("independent")), new Executor((context, token) =>
        {
            if (context.TaskId == "a") throw new InvalidOperationException("must not leak exception details");
            return Task.FromResult(Success());
        })))
        {
            var result = await scheduler.RunAsync();
            Assert.Equal(WorkflowState.Failed, result.State);
            Assert.Equal(1, result.Tasks[0].Attempts);
            Assert.Equal(TaskFailureKind.Permanent, result.Tasks[0].Result!.FailureKind);
            Assert.DoesNotContain("must not leak", result.Tasks[0].Result!.Summary);
            Assert.Equal(WorkflowTaskState.Succeeded, result.Tasks[1].State);
        }
    }

    [Fact]
    public async Task GateIsSharedAcrossSchedulersAndCancelledWriterRetainsLeaseUntilStopped()
    {
        var started = Signal();
        var stopObserved = Signal();
        var actuallyStopped = Signal();
        using (var writer = new WorkflowScheduler(Workflow(Item("writer", AgentRole.Implementer)), new Executor(async (context, token) =>
        {
            started.TrySetResult(true);
            using (token.Register(() => stopObserved.TrySetResult(true)))
                await actuallyStopped.Task;
            return Success();
        })))
        using (var reader = new WorkflowScheduler(Workflow(Item("reader")), new Executor((context, token) => Task.FromResult(Success()))))
        {
            var writeRun = writer.RunAsync();
            await started.Task;
            writer.Cancel();
            await stopObserved.Task;
            var readRun = reader.RunAsync();
            Assert.Equal(WorkflowTaskState.Pending, reader.Snapshot.Tasks[0].State);
            Assert.False(writeRun.IsCompleted);
            actuallyStopped.TrySetResult(true);
            Assert.Equal(WorkflowState.Cancelled, (await writeRun).State);
            Assert.Equal(WorkflowState.Unverified, (await readRun).State);
        }
    }
}
