using System;
using System.Collections.Generic;
using System.IO;

namespace LiteLLM.Core.Orchestration;

public enum WorkflowRecoveryCategory { Pending, Interrupted, Paused, CancellationRequested, Completed, Failed, Cancelled, CannotRecover }

public sealed class WorkflowInventoryEntry
{
    public string ConversationId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public WorkflowRecoveryCategory Category { get; set; }
    public string Objective { get; set; } = "";
    public string Warning { get; set; } = "";
}

/// <summary>Streaming, read-only inventory. One damaged conversation never hides subsequent conversations.</summary>
public static class WorkflowInventory
{
    public static IEnumerable<WorkflowInventoryEntry> Discover(string root)
    {
        if (!Directory.Exists(root)) yield break;
        for (var ancestor = root; !string.IsNullOrEmpty(ancestor); ancestor = Path.GetDirectoryName(ancestor))
            if ((File.GetAttributes(ancestor) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Workflow inventory does not follow linked roots.");
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            string conversation = Path.GetFileName(directory);
            string[] ids;
            WorkflowInventoryEntry? directoryError = null;
            try { ids = new WorkflowStore(directory).ListIds(); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                directoryError = new WorkflowInventoryEntry { ConversationId = conversation, Category = WorkflowRecoveryCategory.CannotRecover, Warning = ex.GetType().Name };
                ids = Array.Empty<string>();
            }
            if (directoryError != null) yield return directoryError;
            foreach (var id in ids)
            {
                var entry = new WorkflowInventoryEntry { ConversationId = conversation, WorkflowId = id };
                try
                {
                    var store = new WorkflowStore(directory);
                    var state = store.LoadLastValid(id, out var backup);
                    entry.Objective = state.Definition.Goal;
                    entry.Category = state.CancellationRequested && state.State != WorkflowState.Cancelled ? WorkflowRecoveryCategory.CancellationRequested :
                        state.State == WorkflowState.Pending ? WorkflowRecoveryCategory.Pending :
                        state.State == WorkflowState.Paused ? WorkflowRecoveryCategory.Paused :
                        state.State == WorkflowState.Running || state.State == WorkflowState.Interrupted ? WorkflowRecoveryCategory.Interrupted :
                        state.State == WorkflowState.Failed ? WorkflowRecoveryCategory.Failed :
                        state.State == WorkflowState.Cancelled ? WorkflowRecoveryCategory.Cancelled : WorkflowRecoveryCategory.Completed;
                    if (backup) { entry.Category = WorkflowRecoveryCategory.CannotRecover; entry.Warning = "Invalid primary; backup is inspection-only."; }
                    else if (state.ConversationId != conversation || state.CheckpointId.Length == 0)
                    { entry.Category = WorkflowRecoveryCategory.CannotRecover; entry.Warning = "Missing identity or checkpoint; explicit inspection required."; }
                    else
                    {
                        store.LoadCheckpoint(id, state.CheckpointId);
                        foreach (var task in state.Tasks)
                        {
                            if (task.Result != null) store.ReadResult(id, task.Result);
                            foreach (var attempt in task.History) if (attempt.Result != null) store.ReadResult(id, attempt.Result);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is UnauthorizedAccessException)
                { entry.Category = WorkflowRecoveryCategory.CannotRecover; entry.Warning = ex.GetType().Name; }
                yield return entry;
            }
        }
    }
}
