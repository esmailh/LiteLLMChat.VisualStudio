using System;
using LiteLLM.Core.Orchestration;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowTransitionValidationTests
{
    [Fact]
    public void EveryAttemptPairRejectsReopeningAndPreservesRejectedLifecycle()
    {
        foreach (WorkflowAttemptState from in Enum.GetValues(typeof(WorkflowAttemptState)))
        foreach (WorkflowAttemptState to in Enum.GetValues(typeof(WorkflowAttemptState)))
        {
            var attempt = new WorkflowAttempt { State = from };
            var valid = from == WorkflowAttemptState.Running && to != WorkflowAttemptState.Running;
            if (valid) { WorkflowTransitions.Finish(attempt, to); Assert.Equal(to, attempt.State); Assert.NotNull(attempt.EndedUtc); }
            else { Assert.Throws<InvalidOperationException>(() => WorkflowTransitions.Finish(attempt, to)); Assert.Equal(from, attempt.State); Assert.Null(attempt.EndedUtc); }
        }
    }

    [Fact]
    public void EveryWorkflowPairIsValidatedForSchedulerResumeAndExplicitRetry()
    {
        foreach (WorkflowState from in Enum.GetValues(typeof(WorkflowState)))
        foreach (WorkflowState to in Enum.GetValues(typeof(WorkflowState)))
        {
            var pair = from + ":" + to;
            var normal = ("|Pending:Running|Pending:Cancelled|Running:Paused|Running:Interrupted|Running:Verified|Running:Unverified|Running:Failed|Running:Cancelled|Paused:Running|Paused:Cancelled|Paused:Interrupted|Interrupted:Pending|Interrupted:Cancelled|").Contains("|" + pair + "|");
            foreach (var mode in new[] { 0, 1, 2 })
            {
                var allowed = mode == 0 ? normal : mode == 1 ? normal || pair == "Pending:Pending" : pair == "Failed:Pending";
                var snapshot = new WorkflowSnapshot { State = from };
                if (allowed) { WorkflowTransitions.Move(snapshot, to, mode != 0, mode == 2); Assert.Equal(to, snapshot.State); }
                else { Assert.Throws<InvalidOperationException>(() => WorkflowTransitions.Move(snapshot, to, mode != 0, mode == 2)); Assert.Equal(from, snapshot.State); }
            }
        }
    }

    [Fact]
    public void EveryTaskPairIsValidatedAndForeignTasksCannotBeRewritten()
    {
        foreach (WorkflowTaskState from in Enum.GetValues(typeof(WorkflowTaskState)))
        foreach (WorkflowTaskState to in Enum.GetValues(typeof(WorkflowTaskState)))
        {
            var pair = from + ":" + to;
            var normal = ("|Pending:Running|Pending:Cancelled|Pending:Blocked|Running:Succeeded|Running:Failed|Running:Cancelled|Running:Interrupted|Interrupted:Pending|").Contains("|" + pair + "|");
            foreach (var mode in new[] { 0, 1, 2 })
            {
                var allowed = mode == 0 ? normal : mode == 1 ? normal || pair == "Interrupted:Cancelled" : pair == "Failed:Pending" || pair == "Blocked:Pending";
                var snapshot = new WorkflowSnapshot(); var task = new WorkflowTaskSnapshot { State = from }; snapshot.Tasks.Add(task);
                if (allowed) { WorkflowTransitions.Move(snapshot, task, to, mode != 0, mode == 2); Assert.Equal(to, task.State); }
                else { Assert.Throws<InvalidOperationException>(() => WorkflowTransitions.Move(snapshot, task, to, mode != 0, mode == 2)); Assert.Equal(from, task.State); }
            }
        }
        Assert.Throws<InvalidOperationException>(() => WorkflowTransitions.Move(new WorkflowSnapshot(), new WorkflowTaskSnapshot(), WorkflowTaskState.Running));
    }
}
