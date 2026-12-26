using System;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class OrchestrationSnapshotRegressionTests
{
    private static WorkflowSnapshot Snapshot() => WorkflowSnapshot.Create(new WorkflowDefinition {
        Goal = "Validate untrusted recovery state", Tasks = { new WorkflowTaskDefinition {
            Id = "a", Title = "Inspect", Instructions = "Inspect source", Role = AgentRole.Researcher } } });

    [Theory]
    [InlineData(WorkflowTaskState.Pending)]
    [InlineData(WorkflowTaskState.Running)]
    [InlineData(WorkflowTaskState.Blocked)]
    public void UnfinishedTasksCannotSmuggleAnAcceptedResult(WorkflowTaskState state)
    {
        var snapshot = Snapshot();
        snapshot.State = WorkflowState.Running;
        snapshot.Tasks[0].State = state;
        snapshot.Tasks[0].Attempts = state == WorkflowTaskState.Running ? 1 : 0;
        snapshot.Tasks[0].Result = new TaskExecutionResult { Summary = "Unexecuted success" };
        Assert.Throws<ArgumentException>(() => snapshot.Validate());
    }

    [Fact]
    public void PendingTasksCannotClaimAnAlreadySpentAttempt()
    {
        var snapshot = Snapshot();
        snapshot.Tasks[0].Attempts = 1;
        Assert.Throws<ArgumentException>(() => snapshot.Validate());
    }

    [Theory]
    [InlineData(WorkflowState.Failed, WorkflowTaskState.Pending)]
    [InlineData(WorkflowState.Failed, WorkflowTaskState.Running)]
    [InlineData(WorkflowState.Cancelled, WorkflowTaskState.Pending)]
    [InlineData(WorkflowState.Cancelled, WorkflowTaskState.Running)]
    public void TerminalWorkflowsCannotHideLiveTasks(WorkflowState state, WorkflowTaskState taskState)
    {
        var snapshot = Snapshot();
        snapshot.State = state;
        snapshot.Tasks[0].State = taskState;
        snapshot.Tasks[0].Attempts = taskState == WorkflowTaskState.Running ? 1 : 0;
        Assert.Throws<ArgumentException>(() => snapshot.Validate());
    }

    [Fact]
    public void SnapshotCreationDoesNotAliasCallerDefinitions()
    {
        var snapshot = Snapshot();
        var second = WorkflowSnapshot.Create(snapshot.Definition);
        snapshot.Definition.Tasks[0].Instructions = "Changed after scheduling";
        Assert.Equal("Inspect source", second.Definition.Tasks[0].Instructions);
    }
}
