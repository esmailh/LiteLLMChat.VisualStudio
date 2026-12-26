using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LiteLLM.Core.Orchestration;
using Newtonsoft.Json;

namespace LiteLLM.VisualStudio;

public partial class ChatControl
{
    private StackPanel? _workflowRecovery;

    private async Task RefreshWorkflowRecoveryAsync()
    {
        try { await ShowWorkflowRecoveryAsync(); }
        catch (Exception ex) { if (!_disposed) AddToolNote("workflow", "Workflow discovery failed · " + ex.GetType().Name, false); }
    }

    private async Task ShowWorkflowRecoveryAsync()
    {
        if (_disposed || _generation != null || string.Equals(Services.ActiveSession.ExecutionBackend, "claude", StringComparison.OrdinalIgnoreCase)) return;
        var root = await SolutionRootAsync();
        if (string.IsNullOrEmpty(root)) return;
        var conversation = Services.ActiveSession.Id.ToString();
        var store = new WorkflowStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LiteLLM.VisualStudio", "workflows", conversation));
        var recovery = new WorkflowRecovery(store);
        var records = await Task.Run(() => recovery.Discover(root!, conversation));
        if (_disposed || _generation != null || conversation != Services.ActiveSession.Id.ToString()) return;
        if (_workflowRecovery != null) Messages.Children.Remove(_workflowRecovery);
        var panel = new StackPanel { Margin = new Thickness(4) };
        _workflowRecovery = panel;
        var others = LiteLlmPackage.Instance.WorkflowInventoryEntries.Where(e => e.ConversationId != conversation &&
            e.Category != WorkflowRecoveryCategory.Completed && e.Category != WorkflowRecoveryCategory.Cancelled).ToList();
        if (others.Count > 0)
            panel.Children.Add(new Expander { Header = "Recovery inventory · other conversations (" + others.Count + ")",
                Content = new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Text = string.Join("\n", others.Select(e => e.ConversationId + " / " + e.WorkflowId + " · " + e.Category + " · " + e.Objective + " · " + e.Warning)) } });
        foreach (var record in records.Where(r => r.Snapshot == null || (r.Snapshot.State != WorkflowState.Verified &&
            r.Snapshot.State != WorkflowState.Unverified && r.Snapshot.State != WorkflowState.Cancelled)))
        {
            var state = record.Snapshot;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Workflow recovery · " + record.Id + "\n" +
                (state?.Definition.Goal ?? "Restoration failed") + "\n" + state?.UpdatedUtc.ToString("u") + " · " + state?.State +
                "\nCompleted: " + record.Tasks.Count(t => t.Classification == TaskRecoveryClassification.AlreadyCompleted) +
                " · Pending: " + state?.Tasks.Count(t => t.State == WorkflowTaskState.Pending) +
                " · Interrupted: " + record.Tasks.Count(t => t.Classification == TaskRecoveryClassification.RequiresReconciliation) +
                " · Failed: " + state?.Tasks.Count(t => t.State == WorkflowTaskState.Failed) + "\n" + record.Warning });
            var details = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 250,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = string.Join("\n", record.Tasks.Select(t => t.TaskId + " · " + t.Classification + " · " + t.Reason)) +
                "\n" + JsonConvert.SerializeObject(state?.Tasks, Formatting.Indented) };
            panel.Children.Add(new Expander { Header = "Inspect task history and previous results", Content = details });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var uncertain = record.Tasks.Any(t => t.Classification == TaskRecoveryClassification.RequiresReconciliation);
            var resume = new Button { Content = uncertain ? "Reconcile and authorize rerun…" : "Resume safe tasks",
                IsEnabled = state != null && record.Warning.Length == 0 && record.Tasks.Count > 0 &&
                    !record.Tasks.Any(t => t.Classification == TaskRecoveryClassification.CannotRecover) };
            resume.Click += async (_, __) => {
                if (_generation != null || conversation != Services.ActiveSession.Id.ToString() || !TrySelectedModel(out var model)) return;
                if (uncertain && MessageBox.Show("The execution outcome is uncertain. Previous operations may already have occurred. Authorize rerunning interrupted tasks? Completed tasks will not be rerun.",
                    "Reconcile workflow", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                SetBusy(true); _generation = new CancellationTokenSource();
                try {
                    var prepared = await Task.Run(() => recovery.PrepareResume(record.Id, root!, conversation, uncertain));
                    var coordinator = new MultiAgentCoordinator(this, Services, model, root, conversation, _generation.Token, Services.ActiveSession.ExtraRoots);
                    await coordinator.ResumeAsync(prepared, store);
                }
                catch (Exception ex) { AddToolNote("workflow", "Workflow recovery failed · " + ex.Message, false); }
                finally { _generation.Dispose(); _generation = null; SetBusy(false); await ShowWorkflowRecoveryAsync(); }
            };
            var cancel = new Button { Content = "Cancel workflow", IsEnabled = state != null && record.Warning.Length == 0 && state.State != WorkflowState.Failed };
            cancel.Click += async (_, __) => {
                if (_generation != null || conversation != Services.ActiveSession.Id.ToString() || MessageBox.Show("Persist cancellation of this workflow? No files or worktrees will be deleted.", "Cancel workflow", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                try { await Task.Run(() => recovery.Cancel(record.Id)); await ShowWorkflowRecoveryAsync(); }
                catch (Exception ex) { AddToolNote("workflow", "Workflow cancellation failed · " + ex.Message, false); }
            };
            buttons.Children.Add(resume); buttons.Children.Add(cancel); panel.Children.Add(buttons);
            if (state != null && state.State == WorkflowState.Failed && record.Warning.Length == 0)
            foreach (var failed in state.Tasks.Where(t => t.State == WorkflowTaskState.Failed))
            {
                var retry = new Button { Content = "Authorize retry · " + failed.Id,
                    IsEnabled = failed.History.Count > 0 && failed.History.Count < state.Definition.Tasks.Single(t => t.Id == failed.Id).MaxRetries + 1 };
                retry.Click += async (_, __) => {
                    if (_generation != null || conversation != Services.ActiveSession.Id.ToString() || !TrySelectedModel(out var model)) return;
                    if (MessageBox.Show("Retry this failed task under its existing execution budget? Previous attempts are retained. External effects may already have occurred.",
                        "Authorize retry", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    SetBusy(true); _generation = new CancellationTokenSource();
                    try {
                        var prepared = await Task.Run(() => recovery.AuthorizeRetry(record.Id, failed.Id, root!, conversation));
                        var coordinator = new MultiAgentCoordinator(this, Services, model, root, conversation, _generation.Token, Services.ActiveSession.ExtraRoots);
                        await coordinator.ResumeAsync(prepared, store);
                    }
                    catch (Exception ex) { AddToolNote("workflow", "Workflow retry failed · " + ex.Message, false); }
                    finally { _generation.Dispose(); _generation = null; SetBusy(false); await ShowWorkflowRecoveryAsync(); }
                };
                panel.Children.Add(retry);
            }
        }
        if (panel.Children.Count > 0) Messages.Children.Add(panel);
    }
}
