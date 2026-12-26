using System;
using System.IO;
using System.Linq;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowInventoryTests
{
    [Fact]
    public void AllConversationsAndStatesAreInventoriedWithoutMutationOrExecution()
    {
        var root = Path.Combine(Path.GetTempPath(), "workflow-inventory-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (WorkflowState status in Enum.GetValues(typeof(WorkflowState)))
            {
                var store = new WorkflowStore(Path.Combine(root, status.ToString()));
                var snapshot = WorkflowSnapshot.Create(new WorkflowDefinition { Goal = "Inventory", Tasks = {
                    new WorkflowTaskDefinition { Id = "a", Title = "Inspect", Instructions = "Inspect", Role = AgentRole.Researcher, RequiresVerification = status == WorkflowState.Verified } } });
                snapshot.ConversationId = status.ToString(); snapshot.WorkspaceRoot = root; snapshot.State = status;
                var task = snapshot.Tasks[0];
                if (status == WorkflowState.Failed) { task.State = WorkflowTaskState.Failed; task.Attempts = 1; task.Result = TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Failed"); }
                if (status == WorkflowState.Cancelled) { task.State = WorkflowTaskState.Cancelled; snapshot.CancellationRequested = true; }
                if (status == WorkflowState.Verified || status == WorkflowState.Unverified) {
                    task.State = WorkflowTaskState.Succeeded; task.Attempts = 1;
                    task.Result = new TaskExecutionResult { Summary = "Inspected", Verified = status == WorkflowState.Verified };
                    task.Result.Evidence.Add("Inventory test verifier evidence");
                }
                snapshot.CheckpointId = store.CreateCheckpoint(snapshot); store.SaveVersioned(snapshot);
            }
            var corrupt = Path.Combine(root, "broken"); Directory.CreateDirectory(corrupt); File.WriteAllText(Path.Combine(corrupt, "bad.json"), "{unfinished");
            var cancel = new WorkflowStore(Path.Combine(root, "Running"));
            var running = cancel.LoadLastValid(cancel.ListIds().Single(), out _);
            running.CancellationRequested = true; running.CheckpointId = cancel.CreateCheckpoint(running); cancel.SaveVersioned(running);
            var before = Directory.GetFiles(root, "*.json", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllText);
            var first = WorkflowInventory.Discover(root).ToArray();
            var second = WorkflowInventory.Discover(root).ToArray();
            Assert.Equal(9, first.Length);
            Assert.Equal(first.Select(e => e.Category), second.Select(e => e.Category));
            Assert.Contains(first, e => e.Category == WorkflowRecoveryCategory.Pending);
            Assert.Contains(first, e => e.Category == WorkflowRecoveryCategory.Paused);
            Assert.Contains(first, e => e.Category == WorkflowRecoveryCategory.Interrupted);
            Assert.Contains(first, e => e.Category == WorkflowRecoveryCategory.CancellationRequested);
            Assert.Contains(first, e => e.Category == WorkflowRecoveryCategory.CannotRecover);
            Assert.Equal(2, first.Count(e => e.Category == WorkflowRecoveryCategory.Completed));
            foreach (var item in before) Assert.Equal(item.Value, File.ReadAllText(item.Key));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
