using System;
using System.Linq;
using Newtonsoft.Json;

namespace LiteLLM.Core.Orchestration;

/// <summary>Store-level authorization for committed version-2 snapshots. Normal scheduling transitions are
/// accepted, recovery-only transitions require the appended recovery decision, and completed work, attempt
/// identity, definitions and workspace identity can never be rewritten through a revision-valid save.</summary>
public static class WorkflowStateAuthorization
{
    private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        TypeNameHandling = TypeNameHandling.None,
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        MaxDepth = 32
    };

    public static void ValidateCommittedChange(WorkflowSnapshot previous, WorkflowSnapshot next)
    {
        if (previous == null) throw new ArgumentNullException(nameof(previous));
        if (next == null) throw new ArgumentNullException(nameof(next));
        if (!Same(previous.Definition, next.Definition))
            throw new InvalidOperationException("Workflow definition is immutable after the first committed save.");
        if (previous.CreatedUtc != next.CreatedUtc)
            throw new InvalidOperationException("Workflow creation time is immutable.");
        if (!string.Equals(previous.ConversationId, next.ConversationId, StringComparison.Ordinal) ||
            !string.Equals(previous.WorkspaceRoot, next.WorkspaceRoot, StringComparison.Ordinal))
            throw new InvalidOperationException("Workflow conversation and workspace identity are immutable.");
        if (previous.CancellationRequested && !next.CancellationRequested)
            throw new InvalidOperationException("Cancellation intent cannot be withdrawn.");
        if (next.RecoveryDecisions.Count < previous.RecoveryDecisions.Count ||
            !previous.RecoveryDecisions.SequenceEqual(next.RecoveryDecisions.Take(previous.RecoveryDecisions.Count)))
            throw new InvalidOperationException("Recovery decisions are append-only.");

        var addedDecisions = next.RecoveryDecisions.Skip(previous.RecoveryDecisions.Count).ToList();
        bool recoveryEvidence = addedDecisions.Count > 0;
        bool explicitRetry = addedDecisions.Any(d => d.IndexOf("explicit retry authorized", StringComparison.OrdinalIgnoreCase) >= 0);

        if (previous.State != next.State)
            RequireTransition("workflow", previous.State.ToString(), next.State.ToString(),
                WorkflowTransitions.CanTransition(previous.State, next.State) ||
                (recoveryEvidence && (WorkflowTransitions.CanRecover(previous.State, next.State, explicitRetry) ||
                    ((previous.State == WorkflowState.Running || previous.State == WorkflowState.Paused) && next.State == WorkflowState.Pending))));

        foreach (var oldTask in previous.Tasks)
        {
            var newTask = next.Tasks.SingleOrDefault(t => t.Id == oldTask.Id);
            if (newTask == null) throw new InvalidOperationException("Saved workflow tasks cannot disappear.");
            var definition = next.Definition.Tasks.Single(d => d.Id == oldTask.Id);

            if (oldTask.State != newTask.State)
                RequireTransition("task " + oldTask.Id, oldTask.State.ToString(), newTask.State.ToString(),
                    WorkflowTransitions.CanTransition(oldTask.State, newTask.State) ||
                    (recoveryEvidence && (WorkflowTransitions.CanRecover(oldTask.State, newTask.State, explicitRetry) ||
                        (oldTask.State == WorkflowTaskState.Running && newTask.State == WorkflowTaskState.Pending))));

            ValidateHistory(oldTask, newTask, oldTask.State != newTask.State);

            if (oldTask.State == newTask.State)
            {
                if (oldTask.State == WorkflowTaskState.Running)
                {
                    if (!Same(oldTask.Result, newTask.Result))
                        throw new InvalidOperationException("A running task cannot acquire a result before its state changes.");
                    if (newTask.History.Count == oldTask.History.Count && newTask.Attempts != oldTask.Attempts)
                        throw new InvalidOperationException("Execution attempts changed without a committed transition.");
                    if (newTask.History.Count == oldTask.History.Count + 1 &&
                        (newTask.State != WorkflowTaskState.Running || newTask.Attempts < oldTask.Attempts))
                        throw new InvalidOperationException("A new attempt requires a promoted task and attempt ordinal.");
                }
                else if (!Same(oldTask, newTask))
                    throw new InvalidOperationException("Only a running task may change while its state is unchanged.");
            }
            else
            {
                ValidatePayloadForTransition(oldTask, newTask, definition);
            }
        }
    }

    private static void ValidateHistory(WorkflowTaskSnapshot oldTask, WorkflowTaskSnapshot newTask, bool stateChanged)
    {
        if (newTask.History.Count < oldTask.History.Count)
            throw new InvalidOperationException("Execution history cannot be removed.");
        if (newTask.History.Count > oldTask.History.Count + 1)
            throw new InvalidOperationException("Only one execution attempt may be appended per committed transition.");
        for (var index = 0; index < oldTask.History.Count; index++)
        {
            var oldAttempt = oldTask.History[index];
            var nextAttempt = newTask.History[index];
            if (oldAttempt.ExecutionId != nextAttempt.ExecutionId || oldAttempt.PreviousExecutionId != nextAttempt.PreviousExecutionId ||
                oldAttempt.AgentId != nextAttempt.AgentId || oldAttempt.Number != nextAttempt.Number || oldAttempt.StartedUtc != nextAttempt.StartedUtc ||
                oldAttempt.WorkflowId != nextAttempt.WorkflowId || oldAttempt.TaskId != nextAttempt.TaskId || oldAttempt.Role != nextAttempt.Role ||
                oldAttempt.CheckpointId != nextAttempt.CheckpointId || !oldAttempt.ParentTaskIds.SequenceEqual(nextAttempt.ParentTaskIds) ||
                !Same(oldAttempt.Metadata, nextAttempt.Metadata))
                throw new InvalidOperationException("Execution identity is immutable.");
            if (oldAttempt.State != WorkflowAttemptState.Running)
            {
                if (!Same(oldAttempt, nextAttempt))
                    throw new InvalidOperationException("Completed execution history is immutable.");
                continue;
            }
            if (nextAttempt.State == WorkflowAttemptState.Running)
            {
                if (!Same(oldAttempt, nextAttempt))
                    throw new InvalidOperationException("A running attempt has no terminal payload yet.");
            }
            else
            {
                if (!WorkflowTransitions.CanTransition(oldAttempt.State, nextAttempt.State) || !nextAttempt.EndedUtc.HasValue)
                    throw new InvalidOperationException("Invalid attempt transition: " + oldAttempt.State + " -> " + nextAttempt.State);
                var expected = WorkflowSnapshot.Copy(oldAttempt);
                expected.State = nextAttempt.State;
                expected.EndedUtc = nextAttempt.EndedUtc;
                expected.Result = WorkflowSnapshot.Copy(nextAttempt.Result);
                if (!Same(expected, nextAttempt))
                    throw new InvalidOperationException("An attempt may only transition from Running with its end time and result.");
            }
        }
        if (newTask.History.Count == oldTask.History.Count + 1)
        {
            var previouslyLast = oldTask.History.LastOrDefault();
            if (previouslyLast != null && previouslyLast.State == WorkflowAttemptState.Running)
                throw new InvalidOperationException("An unfinished attempt cannot be followed by another attempt.");
            if (newTask.State != WorkflowTaskState.Running || !stateChanged && oldTask.State != WorkflowTaskState.Running)
                throw new InvalidOperationException("A new attempt can only be appended while the task is running.");
            var appended = newTask.History[newTask.History.Count - 1];
            if (appended.State != WorkflowAttemptState.Running || appended.EndedUtc.HasValue || appended.Result != null)
                throw new InvalidOperationException("A newly appended attempt must start in the Running state.");
        }
    }

    private static void ValidatePayloadForTransition(WorkflowTaskSnapshot oldTask, WorkflowTaskSnapshot newTask, WorkflowTaskDefinition definition)
    {
        switch (newTask.State)
        {
            case WorkflowTaskState.Running:
                if (newTask.Result != null || oldTask.History.Count != newTask.History.Count ||
                    newTask.History.Count != oldTask.History.Count)
                    throw new InvalidOperationException("Dispatch cannot attach a result or rewrite history.");
                break;
            case WorkflowTaskState.Pending:
                if (newTask.Result != null || newTask.Attempts != 0)
                    throw new InvalidOperationException("A recovered or retried task must clear the previous result and attempt counter.");
                break;
            case WorkflowTaskState.Succeeded:
            case WorkflowTaskState.Failed:
                if (newTask.Result == null)
                    throw new InvalidOperationException("A completed task requires a result.");
                break;
            case WorkflowTaskState.Cancelled:
            case WorkflowTaskState.Interrupted:
                break;
            case WorkflowTaskState.Blocked:
                if (newTask.Result != null || newTask.Attempts != oldTask.Attempts)
                    throw new InvalidOperationException("A blocked task retains its start state without a result.");
                break;
        }
    }

    private static void RequireTransition(string scope, string from, string to, bool allowed)
    {
        if (!allowed) throw new InvalidOperationException("Invalid " + scope + " transition: " + from + " -> " + to);
    }

    private static bool Same<T>(T left, T right) =>
        string.Equals(JsonConvert.SerializeObject(left, Settings), JsonConvert.SerializeObject(right, Settings), StringComparison.Ordinal);
}
