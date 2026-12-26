using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class OrchestrationStoreTests
{
    private sealed class Executor : IWorkflowTaskExecutor
    {
        public int Calls;
        public Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new TaskExecutionResult { Summary = "Completed after explicit resume" });
        }
    }

    private static WorkflowDefinition Definition() => new WorkflowDefinition
    {
        Goal = "Recover safely",
        Tasks = { new WorkflowTaskDefinition { Id = "a", Title = "Task", Instructions = "Investigate", Role = AgentRole.Researcher } }
    };

    [Fact]
    public async Task RunningRecoveryRequiresExplicitResumeAndNeverRunsOnLoad()
    {
        string directory = Path.Combine(Path.GetTempPath(), "orchestration-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WorkflowStore(directory);
            var snapshot = WorkflowSnapshot.Create(Definition());
            snapshot.State = WorkflowState.Running;
            snapshot.Tasks[0].State = WorkflowTaskState.Running;
            snapshot.Tasks[0].Attempts = 1;
            store.Save(snapshot);
            var recovered = store.Load(snapshot.Definition.Id)!;
            Assert.Equal(WorkflowState.Interrupted, recovered.State);
            Assert.Equal(WorkflowTaskState.Interrupted, recovered.Tasks[0].State);
            Assert.Equal(TaskFailureKind.Interrupted, recovered.Tasks[0].Result!.FailureKind);
            var executor = new Executor();
            using (var scheduler = new WorkflowScheduler(recovered, executor))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunAsync());
                Assert.Equal(0, executor.Calls);
                scheduler.Resume();
                Assert.Equal(WorkflowState.Unverified, (await scheduler.RunAsync()).State);
                Assert.Equal(1, executor.Calls);
            }
        }
        finally { if (Directory.Exists(directory)) { foreach (var file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); } }
    }

    [Fact]
    public void RejectsTraversalMalformedAndOversizedDataAndAtomicallyReplaces()
    {
        string directory = Path.Combine(Path.GetTempPath(), "orchestration-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WorkflowStore(directory);
            Assert.Throws<ArgumentException>(() => store.Load("../outside"));
            var snapshot = WorkflowSnapshot.Create(Definition());
            store.Save(snapshot);
            snapshot.Definition.Goal = "Updated goal";
            store.Save(snapshot);
            Assert.Equal("Updated goal", store.Load(snapshot.Definition.Id)!.Definition.Goal);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            string path = Path.Combine(directory, snapshot.Definition.Id + ".json");
            Assert.True(File.Exists(path));
            Assert.True(File.Exists(path + ".bak"));
            File.WriteAllText(path, "{ broken");
            Assert.Throws<InvalidDataException>(() => store.Load(snapshot.Definition.Id));
            using (var stream = new FileStream(path, FileMode.Create)) stream.SetLength(WorkflowStore.MaxFileBytes + 1L);
            Assert.Throws<InvalidDataException>(() => store.Load(snapshot.Definition.Id));
        }
        finally { if (Directory.Exists(directory)) { foreach (var file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); } }
    }
}
