using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace LiteLLM.Core.Orchestration;

public sealed class WorkflowTaskSnapshot
{
    public string Id { get; set; } = "";
    public WorkflowTaskState State { get; set; }
    public int Attempts { get; set; }
    public TaskExecutionResult? Result { get; set; }
    public List<WorkflowAttempt> History { get; set; } = new List<WorkflowAttempt>();
    public DateTime? RetryEligibleUtc { get; set; }
    public string RetryAfterExecutionId { get; set; } = "";
}

public sealed class WorkflowSnapshot
{
    public int Version { get; set; } = 1;
    public long Revision { get; set; }
    public string ConversationId { get; set; } = "";
    public string WorkspaceRoot { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public bool CancellationRequested { get; set; }
    public string CheckpointId { get; set; } = "";
    public List<string> RecoveryDecisions { get; set; } = new List<string>();
    public WorkflowDefinition Definition { get; set; } = new WorkflowDefinition();
    public WorkflowState State { get; set; }
    public List<WorkflowTaskSnapshot> Tasks { get; set; } = new List<WorkflowTaskSnapshot>();
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public static WorkflowSnapshot Create(WorkflowDefinition definition)
    {
        definition.Validate();
        var copy = Copy(definition);
        return new WorkflowSnapshot { Definition = copy, Tasks = copy.Tasks.Select(t => new WorkflowTaskSnapshot { Id = t.Id }).ToList() };
    }

    public void Validate()
    {
        if ((Version != 1 && Version != 2) || Revision < 0 || ConversationId == null || ConversationId.Length > 100 ||
            WorkspaceRoot == null || WorkspaceRoot.Length > 32767 || Definition == null || Tasks == null || !Enum.IsDefined(typeof(WorkflowState), State))
            throw new ArgumentException("Unsupported or invalid workflow snapshot.");
        Definition.Validate();
        if (CheckpointId == null || (CheckpointId.Length != 0 && !Guid.TryParseExact(CheckpointId, "N", out _)) ||
            RecoveryDecisions == null || RecoveryDecisions.Count > 128 || RecoveryDecisions.Any(d => d == null || d.Length > 500))
            throw new ArgumentException("Invalid checkpoint or recovery decisions.");
        if (Tasks.Count != Definition.Tasks.Count || Tasks.Any(t => t == null) ||
            Tasks.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != Tasks.Count ||
            Tasks.Any(t => !Definition.Tasks.Any(d => d.Id == t.Id))) throw new ArgumentException("Snapshot tasks do not match the definition.");
        foreach (var task in Tasks)
        {
            if (task.History == null || task.History.Count > 128) throw new ArgumentException("Invalid attempt history.");
            var executionIds = new HashSet<string>(StringComparer.Ordinal);
            string previousExecution = "";
            foreach (var attempt in task.History)
            {
                if (attempt == null || !Guid.TryParseExact(attempt.ExecutionId, "N", out _) ||
                    !executionIds.Add(attempt.ExecutionId) || attempt.PreviousExecutionId != previousExecution ||
                    attempt.Number != executionIds.Count || string.IsNullOrWhiteSpace(attempt.AgentId) || attempt.AgentId.Length > 200 ||
                    !Enum.IsDefined(typeof(WorkflowAttemptState), attempt.State) || attempt.StartedUtc == default ||
                    (attempt.State == WorkflowAttemptState.Running) != !attempt.EndedUtc.HasValue || attempt.EndedUtc < attempt.StartedUtc)
                    throw new ArgumentException("Invalid execution attempt identity or lifecycle.");
                attempt.Result?.Validate();
                if (attempt.WorkflowId == null || (attempt.WorkflowId.Length != 0 && attempt.WorkflowId != Definition.Id) ||
                    attempt.TaskId == null || (attempt.TaskId.Length != 0 && attempt.TaskId != task.Id) || attempt.Metadata == null ||
                    attempt.Metadata.Backend == null || attempt.Metadata.Backend.Length > 200 || attempt.Metadata.Model == null || attempt.Metadata.Model.Length > 500 ||
                    attempt.Metadata.Mode == null || attempt.Metadata.Mode.Length > 100 || attempt.ParentTaskIds == null ||
                    !attempt.ParentTaskIds.All(id => Definition.Tasks.Single(d => d.Id == task.Id).Dependencies.Contains(id)))
                    throw new ArgumentException("Invalid execution correlation metadata.");
                if (attempt.State == WorkflowAttemptState.Running && (attempt.Result != null || attempt != task.History.Last()))
                    throw new ArgumentException("Only the latest attempt may be running, without a result.");
                if (attempt.State == WorkflowAttemptState.Succeeded && attempt.Result?.Status != TaskResultStatus.Succeeded)
                    throw new ArgumentException("Completed attempt must have a successful result.");
                if (attempt.State == WorkflowAttemptState.Failed && attempt.Result?.Status != TaskResultStatus.Failed)
                    throw new ArgumentException("Failed attempt must retain failure evidence.");
                previousExecution = attempt.ExecutionId;
            }
            var definition = Definition.Tasks.Single(d => d.Id == task.Id);
            if (task.RetryEligibleUtc.HasValue && (task.History.Count == 0 || task.History.Last().State != WorkflowAttemptState.Failed ||
                task.History.Last().Result?.FailureKind != TaskFailureKind.Transient || task.RetryAfterExecutionId != task.History.Last().ExecutionId ||
                task.History.Count >= definition.MaxRetries + 1 || task.RetryEligibleUtc.Value.Kind != DateTimeKind.Utc))
                throw new ArgumentException("Invalid durable retry intent.");
            if (!Enum.IsDefined(typeof(WorkflowTaskState), task.State) || task.Attempts < 0 || task.Attempts > definition.MaxRetries + 1)
                throw new ArgumentException("Invalid task state or attempts.");
            if ((task.State == WorkflowTaskState.Running || task.State == WorkflowTaskState.Succeeded || task.State == WorkflowTaskState.Failed) && task.Attempts == 0)
                throw new ArgumentException("An executed task must record an attempt.");
            task.Result?.Validate();
            if ((task.State == WorkflowTaskState.Pending || task.State == WorkflowTaskState.Running || task.State == WorkflowTaskState.Blocked) && task.Result != null)
                throw new ArgumentException("An unfinished or blocked task cannot already contain a result.");
            if (task.State == WorkflowTaskState.Pending && task.Attempts != 0)
                throw new ArgumentException("Pending tasks cannot claim prior execution attempts.");
            if (task.State == WorkflowTaskState.Succeeded && task.Result?.Status != TaskResultStatus.Succeeded)
                throw new ArgumentException("Successful task requires a successful result.");
            if (task.State == WorkflowTaskState.Failed && task.Result?.Status != TaskResultStatus.Failed)
                throw new ArgumentException("Failed task requires a failure result.");
            if ((task.State == WorkflowTaskState.Succeeded || task.State == WorkflowTaskState.Running) &&
                definition.Dependencies.Any(id => Tasks.Single(t => t.Id == id).State != WorkflowTaskState.Succeeded))
                throw new ArgumentException("Executed task has an unsuccessful dependency.");
        }
        if (State == WorkflowState.Pending && Tasks.Any(t => t.State == WorkflowTaskState.Running || t.State == WorkflowTaskState.Interrupted))
            throw new ArgumentException("Pending workflows cannot contain in-flight or interrupted tasks.");
        if ((State == WorkflowState.Failed || State == WorkflowState.Cancelled) &&
            Tasks.Any(t => t.State == WorkflowTaskState.Pending || t.State == WorkflowTaskState.Running || t.State == WorkflowTaskState.Interrupted))
            throw new ArgumentException("Terminal workflows cannot contain tasks that may still execute.");
        if (State == WorkflowState.Verified || State == WorkflowState.Unverified)
        {
            if (Tasks.Any(t => t.State != WorkflowTaskState.Succeeded)) throw new ArgumentException("Completed workflow has unfinished tasks.");
            bool verified = Definition.Tasks.Any(t => t.RequiresVerification) &&
                Definition.Tasks.Where(t => t.RequiresVerification).All(t => Tasks.Single(s => s.Id == t.Id).Result!.Verified);
            if ((State == WorkflowState.Verified) != verified) throw new ArgumentException("Workflow verification state disagrees with evidence.");
        }
    }

    internal static T Copy<T>(T value) => JsonConvert.DeserializeObject<T>(JsonConvert.SerializeObject(value),
        new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace, TypeNameHandling = TypeNameHandling.None, MaxDepth = 32 })!;
}
