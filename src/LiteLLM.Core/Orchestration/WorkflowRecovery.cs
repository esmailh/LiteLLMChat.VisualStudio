using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LiteLLM.Core.Orchestration;

public enum TaskRecoveryClassification { SafeToResume, RequiresReconciliation, AlreadyCompleted, CannotRecover }

public sealed class WorkflowRecoveryTask
{
    public string TaskId { get; set; } = "";
    public TaskRecoveryClassification Classification { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class WorkflowRecoveryRecord
{
    public string Id { get; set; } = "";
    public WorkflowSnapshot? Snapshot { get; set; }
    public string Warning { get; set; } = "";
    public List<WorkflowRecoveryTask> Tasks { get; set; } = new List<WorkflowRecoveryTask>();
}

/// <summary>Inspection never schedules work. Every recovery mutation revalidates under exclusive execution ownership.</summary>
public sealed class WorkflowRecovery
{
    private readonly WorkflowStore _store;
    public WorkflowRecovery(WorkflowStore store) { _store = store; }

    public IReadOnlyList<WorkflowRecoveryRecord> Discover(string workspace, string conversation)
    {
        return _store.ListIds().Select(id => Inspect(id, workspace, conversation)).ToList();
    }

    public WorkflowRecoveryRecord Inspect(string id, string workspace, string conversation)
    {
        var record = new WorkflowRecoveryRecord { Id = id };
        try
        {
            var raw = _store.LoadLastValid(id, out var backup);
            record.Snapshot = raw;
            if (raw.Definition.Tasks.Any(t => raw.Definition.Roles.Single(r => r.Role == t.Role).Access != WorkspaceAccess.ReadOnly))
                record.Warning = "Writable workflow recovery is blocked until repository/worktree ownership is implemented.";
            if (backup) record.Warning = "Primary snapshot is invalid; backup is inspection-only. Execution is disabled.";
            if (raw.Version < 2 || string.IsNullOrWhiteSpace(raw.WorkspaceRoot) ||
                !Path.IsPathRooted(raw.WorkspaceRoot) || !Directory.Exists(raw.WorkspaceRoot) ||
                !string.Equals(Path.GetFullPath(raw.WorkspaceRoot).TrimEnd('\\', '/'), Path.GetFullPath(workspace).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(raw.ConversationId, conversation, StringComparison.Ordinal))
                record.Warning = "Workspace/conversation identity is missing or does not match. Execution is disabled.";
            if (!string.IsNullOrEmpty(raw.CheckpointId))
            {
                var checkpoint = _store.LoadCheckpoint(id, raw.CheckpointId);
                // Older records captured the pre-commit revision. Accept that documented legacy form.
                if (checkpoint.Revision != raw.Revision && checkpoint.Revision != raw.Revision - 1)
                    record.Warning = "Checkpoint revision does not match the committed workflow. Execution is disabled.";
            }
            else record.Warning = "Committed checkpoint reference is missing. Execution is disabled.";
            foreach (var task in raw.Tasks)
            {
                if (task.Result != null) _store.ReadResult(id, task.Result);
                foreach (var attempt in task.History) if (attempt.Result != null) _store.ReadResult(id, attempt.Result);
                var item = new WorkflowRecoveryTask { TaskId = task.Id };
                if (record.Warning.Length != 0 || raw.CancellationRequested || task.State == WorkflowTaskState.Cancelled ||
                    task.State == WorkflowTaskState.Failed || task.State == WorkflowTaskState.Blocked)
                { item.Classification = TaskRecoveryClassification.CannotRecover; item.Reason = "Invalid identity/checkpoint, cancellation or terminal failure; not eligible for automatic execution."; }
                else if (task.State == WorkflowTaskState.Succeeded)
                {
                    item.Classification = TaskRecoveryClassification.AlreadyCompleted;
                    item.Reason = "Committed successful result retained. Verification remains as recorded; model claims are not independent verification.";
                }
                else if ((task.State == WorkflowTaskState.Pending && task.History.Count == 0) || task.RetryEligibleUtc.HasValue)
                { item.Classification = TaskRecoveryClassification.SafeToResume; item.Reason = task.RetryEligibleUtc.HasValue ? "Committed transient retry intent; persisted eligibility time must be honored." : "No attempt started. Scheduler still enforces dependencies."; }
                else
                { item.Classification = TaskRecoveryClassification.RequiresReconciliation; item.Reason = "Execution outcome is uncertain. Explicit rerun authorization is required; external effects may already have occurred."; }
                record.Tasks.Add(item);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is UnauthorizedAccessException)
        { record.Warning = "Workflow restoration failed (" + ex.GetType().Name + "). No execution is authorized."; }
        return record;
    }

    public WorkflowSnapshot PrepareResume(string id, string workspace, string conversation, bool authorizeUncertain)
    {
        using (_store.AcquireExecutionLease(id))
        {
            var inspection = Inspect(id, workspace, conversation);
            if (inspection.Snapshot == null || inspection.Warning.Length != 0 ||
                inspection.Tasks.Any(t => t.Classification == TaskRecoveryClassification.CannotRecover) ||
                (!authorizeUncertain && inspection.Tasks.Any(t => t.Classification == TaskRecoveryClassification.RequiresReconciliation)))
                throw new InvalidOperationException("Workflow requires explicit reconciliation or cannot be resumed safely.");
            if (inspection.Tasks.All(t => t.Classification == TaskRecoveryClassification.AlreadyCompleted))
                throw new InvalidOperationException("Workflow is already complete.");
            var snapshot = _store.Load(id)!;
            foreach (var task in snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Interrupted))
            {
                if (task.History.Count >= snapshot.Definition.Tasks.Single(t => t.Id == task.Id).MaxRetries + 1)
                    throw new InvalidOperationException("Interrupted task execution budget is exhausted. No rerun was authorized.");
                WorkflowTransitions.Move(snapshot, task, WorkflowTaskState.Pending, recovery: true);
                task.Attempts = 0;
                task.Result = null;
            }
            WorkflowTransitions.Move(snapshot, WorkflowState.Pending, recovery: true);
            snapshot.RecoveryDecisions.Add(DateTime.UtcNow.ToString("O") + (authorizeUncertain ? " explicit uncertain execution rerun authorized" : " safe resume authorized"));
            snapshot.UpdatedUtc = DateTime.UtcNow;
            snapshot.CheckpointId = _store.CreateCheckpoint(snapshot);
            return _store.SaveVersioned(snapshot);
        }
    }

    public WorkflowSnapshot Cancel(string id)
    {
        using (_store.AcquireExecutionLease(id))
        {
            var snapshot = _store.Load(id) ?? throw new InvalidDataException("Workflow not found.");
            if (snapshot.State == WorkflowState.Verified || snapshot.State == WorkflowState.Unverified || snapshot.State == WorkflowState.Failed || snapshot.State == WorkflowState.Cancelled)
                throw new InvalidOperationException("Terminal workflows cannot be cancelled again.");
            foreach (var task in snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Pending || t.State == WorkflowTaskState.Interrupted))
                WorkflowTransitions.Move(snapshot, task, WorkflowTaskState.Cancelled, recovery: true);
            snapshot.CancellationRequested = true;
            WorkflowTransitions.Move(snapshot, WorkflowState.Cancelled, recovery: true);
            snapshot.RecoveryDecisions.Add(DateTime.UtcNow.ToString("O") + " cancellation confirmed after exclusive ownership acquisition");
            snapshot.UpdatedUtc = DateTime.UtcNow;
            snapshot.CheckpointId = _store.CreateCheckpoint(snapshot);
            return _store.SaveVersioned(snapshot);
        }
    }

    public WorkflowSnapshot AuthorizeRetry(string id, string taskId, string workspace, string conversation)
    {
        using (_store.AcquireExecutionLease(id))
        {
            var inspection = Inspect(id, workspace, conversation);
            if (inspection.Warning.Length != 0 || inspection.Snapshot == null || inspection.Snapshot.CancellationRequested)
                throw new InvalidOperationException("Retry requires valid identity/checkpoint and a non-cancelled workflow.");
            var snapshot = _store.Load(id)!;
            if (snapshot.State != WorkflowState.Failed) throw new InvalidOperationException("Only failed workflows are eligible for explicit retry.");
            var task = snapshot.Tasks.Single(t => t.Id == taskId);
            var definition = snapshot.Definition.Tasks.Single(t => t.Id == taskId);
            if (task.State != WorkflowTaskState.Failed || task.History.Count == 0 || task.History.Count >= definition.MaxRetries + 1 ||
                !definition.Dependencies.All(d => snapshot.Tasks.Single(t => t.Id == d).State == WorkflowTaskState.Succeeded))
                throw new InvalidOperationException("Task is not eligible or its configured execution budget is exhausted.");
            WorkflowTransitions.Move(snapshot, task, WorkflowTaskState.Pending, recovery: true, explicitRetry: true);
            task.Attempts = 0; task.Result = null;
            // Blocked descendants never started. Clearing them does not clear completed or cancelled tasks.
            foreach (var blocked in snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Blocked))
                WorkflowTransitions.Move(snapshot, blocked, WorkflowTaskState.Pending, recovery: true, explicitRetry: true);
            WorkflowTransitions.Move(snapshot, WorkflowState.Pending, recovery: true, explicitRetry: true);
            snapshot.RecoveryDecisions.Add(DateTime.UtcNow.ToString("O") + " explicit retry authorized task=" + taskId);
            snapshot.UpdatedUtc = DateTime.UtcNow;
            snapshot.CheckpointId = _store.CreateCheckpoint(snapshot);
            return _store.SaveVersioned(snapshot);
        }
    }
}
