using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowAttemptIntegrationTests
{
    private sealed class Executor : IWorkflowTaskExecutor
    {
        public readonly List<string> Ids = new List<string>();
        public Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken token)
        {
            Ids.Add(context.ExecutionId);
            return Task.FromResult(context.Attempt == 1 ? TaskExecutionResult.Failure(TaskFailureKind.Transient, "Provider unavailable") :
                new TaskExecutionResult { Summary = "Recovered response" });
        }
    }

    [Fact]
    public async Task RetryRetainsDistinctExecutionResultsAcrossFreshStoreLoad()
    {
        var directory = Path.Combine(Path.GetTempPath(), "attempt-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var definition = new WorkflowDefinition { Goal = "Retry safely", Tasks = {
                new WorkflowTaskDefinition { Id = "a", Title = "Inspect", Instructions = "Inspect", Role = AgentRole.Researcher, MaxRetries = 1 } } };
            var executor = new Executor();
            using var scheduler = new WorkflowScheduler(definition, executor);
            var completed = await scheduler.RunAsync();
            new WorkflowStore(directory).SaveVersioned(completed);
            var loaded = new WorkflowStore(directory).Load(definition.Id)!;
            Assert.Equal(2, loaded.Tasks[0].History.Count);
            var first = loaded.Tasks[0].History[0];
            var second = loaded.Tasks[0].History[1];
            Assert.NotEqual(first.ExecutionId, second.ExecutionId);
            Assert.Equal(executor.Ids[0], first.ExecutionId);
            Assert.Equal(first.ExecutionId, second.PreviousExecutionId);
            Assert.Equal(WorkflowAttemptState.Failed, first.State);
            Assert.Equal(TaskFailureKind.Transient, first.Result!.FailureKind);
            Assert.Equal(WorkflowAttemptState.Succeeded, second.State);
            Assert.NotNull(first.EndedUtc);
            Assert.NotNull(second.EndedUtc);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
