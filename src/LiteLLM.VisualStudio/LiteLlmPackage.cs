using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.IO;
using LiteLLM.Core.Orchestration;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace LiteLLM.VisualStudio;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideAutoLoad(UIContextGuids80.NoSolution, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideAutoLoad(UIContextGuids80.SolutionExists, PackageAutoLoadFlags.BackgroundLoad)]
[InstalledProductRegistration("LiteLLM Chat", "Native LiteLLM chat for Visual Studio", "1.0")]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideToolWindow(typeof(ChatToolWindow))]
[ProvideToolWindow(typeof(DashboardToolWindow))]
[ProvideOptionPage(typeof(LiteLlmOptionsPage), "LiteLLM", "General", 0, 0, true)]
[Guid("7A065EF0-9E0D-4BBC-9C0F-06D899FDBBBB")]
public sealed class LiteLlmPackage : AsyncPackage
{
    internal static LiteLlmPackage Instance { get; private set; } = null!;
    internal ExtensionServices Services { get; private set; } = null!;
    internal WorkflowInventoryEntry[] WorkflowInventoryEntries { get; private set; } = Array.Empty<WorkflowInventoryEntry>();
    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        Instance = this;
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        // ExtensionServices reads the DialogPage through AsyncPackage.GetDialogPage.
        // Visual Studio shell services and DialogPage creation are UI-thread-affine.
        Services = new ExtensionServices(this);
        Services.ApplyOptions();
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteLLM.VisualStudio", "workflows");
            WorkflowInventoryEntries = await Task.Run(() => WorkflowInventory.Discover(root).ToArray(), cancellationToken);
            Services.Log("workflow_inventory count=" + WorkflowInventoryEntries.Length);
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
        { Services.Log("workflow_inventory failed type=" + ex.GetType().Name); }
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
        {
            Add(commands, 0x0100, async () => await ShowAsync(typeof(ChatToolWindow)));
            Add(commands, 0x0101, async () => await ShowAsync(typeof(DashboardToolWindow)));
            Add(commands, 0x0105, async () => { var text = await Services.GetSelectionAsync(); await ShowAsync(typeof(ChatToolWindow)); ChatControl.Current?.InsertContext(text); });
        }
    }
    private static void Add(OleMenuCommandService service, int id, Func<Task> action) => service.AddCommand(new MenuCommand((s, e) => ThreadHelper.JoinableTaskFactory.RunAsync(action), new CommandID(new Guid("38BB4A85-6C8E-489E-9CA4-E08258489996"), id)));
    private async Task ShowAsync(Type type) { var pane = await ShowToolWindowAsync(type, 0, true, DisposalToken); if (pane?.Frame == null) throw new NotSupportedException("Cannot create LiteLLM tool window."); }
    internal Task ShowChatAsync() => ShowAsync(typeof(ChatToolWindow));
    /// <summary>Opens the Dashboard on its MCP page. The chat's MCP chip is the shortest path from "MCP is off" to
    /// the control that turns it on, without making the user find the window and the tab.</summary>
    internal async Task ShowDashboardMcpAsync()
    {
        var pane = await ShowToolWindowAsync(typeof(DashboardToolWindow), 0, true, DisposalToken);
        if (pane?.Content is DashboardControl dashboard) dashboard.ShowMcpPage();
    }
    protected override void Dispose(bool disposing) { if (disposing && Services != null) Services.Dispose(); base.Dispose(disposing); }
}
