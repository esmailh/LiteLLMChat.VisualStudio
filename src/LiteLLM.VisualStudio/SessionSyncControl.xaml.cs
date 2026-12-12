using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiteLLM.Core;

namespace LiteLLM.VisualStudio;

/// <summary>The Dashboard's Sessions page: the one place a conversation leaves this machine and comes back.
///
/// It talks to <see cref="SessionSyncClient"/> and to nothing else, so every rule about branches, authentication
/// and merging lives in Core where it can be tested without a window. What this page adds is the two things a
/// window must add: a plain statement of what is about to be written, and the exact log when it is not.
///
/// Nothing runs by itself. A repository address typed into a box is inert until Save, Test, Pull or Push, and a
/// push never starts from the chat — this page is the only caller, and the checkbox list is the whole of the
/// disclosure of what it will contain.</summary>
public partial class SessionSyncControl : UserControl
{
    private static readonly AuthChoice[] AuthChoices =
    {
        new AuthChoice(SessionSyncAuthModes.Credential, "Git credential manager (https)",
            "Whatever Git for Windows has already stored is used. Nothing secret is kept by this page. A repository "
            + "that has never been signed in to fails instead of waiting at a prompt that has no window."),
        new AuthChoice(SessionSyncAuthModes.Token, "Personal access token (https)",
            "The token is protected with Windows DPAPI for this account and sent as one HTTP header. It is never "
            + "written into the repository address or into the branch."),
        new AuthChoice(SessionSyncAuthModes.Ssh, "SSH key (ssh:// or git@host:path)",
            "Uses the key ssh already offers. A passphrase-protected key cannot prompt inside Visual Studio, so it "
            + "must already be loaded in ssh-agent.")
    };

    private bool _busy;
    private bool _loaded;
    private bool _narrow;
    private bool _fillingBranches;
    /// <summary>The branches the last successful connection listed, and the address they belong to. Kept here so a
    /// push can add the branch it just created without another round trip, and so a cached list from another
    /// repository is never used to decide whether this push overwrites something.</summary>
    private List<string> _branches = new List<string>();
    private string _branchesRepository = "";
    /// <summary>The token as it was loaded. The protected copy is only rewritten when this differs, because DPAPI
    /// produces different bytes for the same secret and an unchanged box should not rewrite settings.json.</summary>
    private string _loadedToken = "";
    private CancellationTokenSource? _cts;

    private ExtensionServices Services => LiteLlmPackage.Instance.Services;

    public SessionSyncControl()
    {
        InitializeComponent();
        VsTheme.Apply(this);
        AuthBox.ItemsSource = AuthChoices;
        RepoBox.TextChanged += Repo_Changed;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
        {
            Services.SessionsChanged += SessionsChanged;
            LoadSettings();
            _loaded = true;
        }
        ApplyLayout(ActualWidth < 640);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Services.SessionsChanged -= SessionsChanged;

    private void SessionsChanged(object sender, EventArgs e) => Dispatcher.Invoke(RefreshConversations);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width < 640);

    private void ApplyLayout(bool narrow)
    {
        if (_narrow == narrow) return;
        _narrow = narrow;
        Grid.SetRow(HeaderActions, narrow ? 1 : 0);
        Grid.SetColumn(HeaderActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(HeaderActions, narrow ? 2 : 1);
        HeaderActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        HeaderActions.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        HeaderText.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 12, 0);
    }

    private void LoadSettings()
    {
        var sync = Services.Settings.SessionSync;
        RepoBox.Text = sync.RepositoryUrl ?? "";
        BranchBox.Text = sync.Branch ?? "";
        UsernameBox.Text = string.IsNullOrWhiteSpace(sync.Username) ? "x-access-token" : sync.Username;
        _loadedToken = SessionSyncSecrets.Unprotect(sync.ProtectedToken);
        TokenBox.Password = _loadedToken;
        IncludeAll.IsChecked = sync.IncludeAllSolutions;
        AuthBox.SelectedValue = SessionSyncAuthModes.Normalize(sync.Authentication);
        if (AuthBox.SelectedIndex < 0) AuthBox.SelectedIndex = 0;
        ApplyAuth();
        RefreshConversations();
        var last = DescribeLastPush(sync);
        if (last.Length > 0) StatusCaption.Text = last;
    }

    private static string DescribeLastPush(SessionSyncSettings sync)
    {
        if (string.IsNullOrWhiteSpace(sync.LastBranch)) return "";
        var when = DateTime.TryParse(sync.LastPushUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? " on " + parsed.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "";
        return "Last push: " + sync.LastBranch + when + ".";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var options = BuildOptions();
        if (!ApplyToSettings(options, out var error)) { ShowMessage(error, "", false); return; }
        var sync = Services.Settings.SessionSync;
        var tokenNote = SelectedAuth().Value == SessionSyncAuthModes.Token
            ? " The token is stored protected for this Windows account."
            : "";
        ShowMessage("Settings saved.",
            "Repository: " + sync.RepositoryUrl + " · " + LabelOf(sync.Authentication) + "." + tokenNote, true);
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var options = BuildOptions();
        if (!ApplyToSettings(options, out var error)) { ShowMessage(error, "", false); return; }
        Begin("Connecting to the repository…", "Reading the branch list. Nothing is written.");
        SessionSyncOutcome outcome;
        try { outcome = await RunAsync(token => new SessionSyncClient(ExecuteGitAsync).TestAsync(options, token)); }
        finally { End(); }
        if (outcome.Ok) FillBranches(outcome);
        ShowOutcome(outcome, "");
    }

    private async void Pull_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var options = BuildOptions();
        if (options.Branch.Length == 0)
        {
            ShowMessage("Enter the branch to pull from, or read the repository's branches and pick one.", "", false);
            return;
        }
        if (!ApplyToSettings(options, out var error)) { ShowMessage(error, "", false); return; }
        Begin("Reading " + options.Branch + "…", "The branch is read in a copy of the repository, not in the solution's folder.");
        SessionSyncOutcome outcome;
        try { outcome = await RunAsync(token => new SessionSyncClient(ExecuteGitAsync).PullAsync(options, token)); }
        finally { End(); }
        if (!outcome.Ok) { ShowOutcome(outcome, ""); return; }

        // Merge on this thread: the document and the chat list both live here, and the imported conversations are
        // already bounded by SessionSyncPack.Read, so this is the only step that can decide what the user sees.
        SessionSyncPack.Merge(Services.Sessions, outcome.Imported, out var added, out var updated, out var skipped);
        if (added + updated > 0 || skipped > 0) Services.SaveSessions();
        var parts = new List<string>();
        if (added > 0) parts.Add(added + " added");
        if (updated > 0) parts.Add(updated + " updated");
        if (skipped > 0) parts.Add(skipped + " skipped — this solution already keeps its " + ChatStateLimits.MaxSessions + " newest conversations");
        var caption = parts.Count == 0 ? "Nothing was changed here." : string.Join(" · ", parts) + ".";
        if (outcome.Warnings.Count > 0) caption += " " + string.Join(" ", outcome.Warnings.Take(4));
        Services.Log("Conversations pulled from " + outcome.Branch + ": " + added + " added, " + updated + " updated, "
            + skipped + " skipped.");
        RefreshConversations();
        ShowMessage(outcome.Summary, caption, true, outcome.Detail);
    }

    private async void Push_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var options = BuildOptions();
        if (!ApplyToSettings(options, out var error)) { ShowMessage(error, "", false); return; }
        var sessions = ConversationsToPush();
        if (sessions.Count == 0) { ShowMessage("There is no conversation with messages to push yet.", "", false); return; }
        // A push onto a branch that already exists replaces what an earlier push wrote there. That is worth one
        // question; a new branch writes nothing anyone could lose, so it does not ask. The cache is only trusted
        // for the address it was read from.
        var knownHere = string.Equals(_branchesRepository, options.RepositoryUrl, StringComparison.OrdinalIgnoreCase);
        if (knownHere && _branches.Contains(options.Branch, StringComparer.Ordinal)
            && MessageBox.Show(
                "Push to " + options.Branch + "?\n\nIts sessions folder is replaced by the " + sessions.Count
                + " conversation(s) listed here. Other files on the branch are left alone, and nothing is force-pushed.",
                "Conversations in Git", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        Begin("Pushing " + sessions.Count + " conversation(s)…", "Preparing a copy of the repository outside the solution's folder.");
        SessionSyncOutcome outcome;
        try { outcome = await RunAsync(token => new SessionSyncClient(ExecuteGitAsync).PushAsync(options, sessions, token)); }
        finally { End(); }
        if (outcome.Ok)
        {
            // The branch that was actually written is what the box should say from now on: it is the one Pull can
            // read, and pressing Push again updates that same branch instead of scattering one branch per click.
            var sync = Services.Settings.SessionSync;
            sync.LastBranch = outcome.Branch;
            sync.LastPushUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            BranchBox.Text = outcome.Branch;
            BranchHint.Text = "Push again to add a commit to this branch, or clear the box to create a new "
                + "sessions/<date-time> branch on the next push.";
            if (knownHere && _branches.Count > 0 && !_branches.Contains(outcome.Branch, StringComparer.Ordinal))
            {
                _branches.Add(outcome.Branch);
                _branches.Sort(StringComparer.OrdinalIgnoreCase);
                _fillingBranches = true;
                try
                {
                    BranchPicker.ItemsSource = null;
                    BranchPicker.ItemsSource = _branches;
                    BranchPicker.SelectedItem = outcome.Branch;
                }
                finally { _fillingBranches = false; }
            }
            try { ApplyToSettings(BuildOptions(), out _); }
            catch (Exception ex) { Services.Log("Sync settings could not be saved: " + ex.Message); }
            Services.Log("Conversations pushed to " + outcome.Branch + " · " + outcome.Sessions + " conversation(s).");
        }
        ShowOutcome(outcome, "");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) return;
        StatusCaption.Text = "Cancelling…";
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void BranchPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingBranches) return;
        if (BranchPicker.SelectedItem is string branch && branch.Length > 0) BranchBox.Text = branch;
    }

    private void Auth_Changed(object sender, SelectionChangedEventArgs e) => ApplyAuth();

    private void IncludeAll_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        RefreshConversations();
    }

    /// <summary>A branch list belongs to the address it was read from, so changing the address hides it rather
    /// than leaving another repository's branches in the picker.</summary>
    private void Repo_Changed(object sender, TextChangedEventArgs e)
    {
        if (string.Equals((RepoBox.Text ?? "").Trim(), _branchesRepository, StringComparison.OrdinalIgnoreCase)) return;
        _branches.Clear();
        BranchPicker.ItemsSource = null;
        BranchPicker.Visibility = Visibility.Collapsed;
    }

    private void ApplyAuth()
    {
        var choice = SelectedAuth();
        AuthHint.Text = choice.Hint;
        var tokenMode = choice.Value == SessionSyncAuthModes.Token;
        TokenPanel.Visibility = tokenMode ? Visibility.Visible : Visibility.Collapsed;
        TokenWarning.Visibility = tokenMode ? Visibility.Visible : Visibility.Collapsed;
        TokenWarning.Text = tokenMode
            ? "The token is stored protected for this Windows account and is never written into the branch. Anything "
              + "that can sign in as this account can read it, so prefer the narrowest repository scope the host offers."
            : "";
    }

    private AuthChoice SelectedAuth() =>
        AuthBox.SelectedItem as AuthChoice ?? AuthChoices[0];

    private static string LabelOf(string value)
    {
        var choice = AuthChoices.FirstOrDefault(candidate => candidate.Value == SessionSyncAuthModes.Normalize(value));
        return choice?.Label ?? AuthChoices[0].Label;
    }

    private SessionSyncOptions BuildOptions()
    {
        var sync = Services.Settings.SessionSync;
        return new SessionSyncOptions
        {
            RepositoryUrl = (RepoBox.Text ?? "").Trim(),
            Branch = (BranchBox.Text ?? "").Trim(),
            Authentication = SelectedAuth().Value,
            Username = (UsernameBox.Text ?? "").Trim(),
            Token = TokenBox.Password ?? "",
            TimeoutSeconds = sync.TimeoutSeconds > 0 ? sync.TimeoutSeconds : 300,
            WorkDirectory = SessionSyncOptions.DefaultWorkDirectory
        };
    }

    /// <summary>Validates first, so a refused address or branch is never written into settings — a repository that
    /// looks configured but cannot be used is worse than one that refuses to save.</summary>
    private bool ApplyToSettings(SessionSyncOptions options, out string error)
    {
        if (!SessionSyncOptions.TryValidate(options, out error)) return false;
        var sync = Services.Settings.SessionSync;
        sync.RepositoryUrl = options.RepositoryUrl;
        sync.Branch = options.Branch;
        sync.Authentication = SessionSyncAuthModes.Normalize(options.Authentication);
        sync.Username = options.Username;
        sync.IncludeAllSolutions = IncludeAll.IsChecked == true;
        if (!string.Equals(options.Token, _loadedToken, StringComparison.Ordinal))
        {
            sync.ProtectedToken = SessionSyncSecrets.Protect(options.Token);
            _loadedToken = options.Token;
        }
        try { Services.Save(); }
        catch (Exception ex)
        {
            error = "The settings could not be saved: " + ex.Message;
            Services.Log("Sync settings: " + ex);
            return false;
        }
        return true;
    }

    /// <summary>Every conversation this push would write, resolved once on this thread. Empty conversations are
    /// left out, and a copy of the same conversation in another solution is represented by its newest version.</summary>
    private List<ChatSessionState> ConversationsToPush()
    {
        IEnumerable<ChatSessionState> sessions = IncludeAll.IsChecked == true
            ? ChatSessionStore.LoadAllSaved().SelectMany(document => document.Sessions ?? new List<ChatSessionState>())
            : Services.Sessions.Sessions;
        return sessions
            .Where(session => session != null && session.HasMessages)
            .GroupBy(session => session.Id)
            .Select(group => group.OrderByDescending(session => session.UpdatedUtc).First())
            .OrderByDescending(session => session.UpdatedUtc)
            .ToList();
    }

    private void RefreshConversations()
    {
        var sessions = ConversationsToPush();
        Conversations.ItemsSource = sessions.Select(session => new ConversationRow(session)).ToList();
        var messages = sessions.Sum(session => (session.Turns ?? new List<ChatTurnState>()).Sum(turn => turn.Messages?.Count ?? 0));
        CountText.Text = sessions.Count == 0
            ? "nothing with messages yet"
            : sessions.Count + (sessions.Count == 1 ? " conversation" : " conversations") + " · " + messages
              + (messages == 1 ? " message" : " messages");
    }

    private void FillBranches(SessionSyncOutcome outcome)
    {
        var names = outcome.Branches;
        _branches = names.ToList();
        _branchesRepository = (RepoBox.Text ?? "").Trim();
        _fillingBranches = true;
        try
        {
            if (names.Count == 0)
            {
                BranchPicker.ItemsSource = null;
                BranchPicker.Visibility = Visibility.Collapsed;
                BranchHint.Text = "The repository has no branch yet. Leave the box empty to create sessions/<date-time> on the next push.";
                return;
            }
            BranchPicker.ItemsSource = _branches;
            BranchPicker.Visibility = Visibility.Visible;
            var typed = (BranchBox.Text ?? "").Trim();
            var match = names.FirstOrDefault(name => string.Equals(name, typed, StringComparison.Ordinal));
            if (match != null) BranchPicker.SelectedItem = match;
            BranchHint.Text = typed.Length == 0
                ? names.Count + " branch(es) on the repository. Leave the box empty to create sessions/<date-time> on the next push."
                : match != null
                    ? "This branch exists. A push adds one commit to it; Pull reads it."
                    : "This branch does not exist yet. A push creates it with an empty history.";
        }
        finally { _fillingBranches = false; }
    }

    private Task<CommandExecutionResult> ExecuteGitAsync(SessionSyncCommand command, TimeSpan timeout, CancellationToken token) =>
        CommandExecutor.ExecuteFileAsync(command.Executable, command.Arguments, command.WorkingDirectory, timeout, token,
            command.Environment);

    private async Task<SessionSyncOutcome> RunAsync(Func<CancellationToken, Task<SessionSyncOutcome>> run)
    {
        var token = _cts?.Token ?? CancellationToken.None;
        try { return await run(token); }
        catch (Exception ex)
        {
            return new SessionSyncOutcome { Ok = false, Summary = "The operation failed: " + ex.Message, Detail = ex.ToString() };
        }
    }

    private void Begin(string title, string caption)
    {
        _busy = true;
        _cts = new CancellationTokenSource();
        ShowMessage(title, caption, true);
        DetailExpander.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        SetActionsEnabled(false);
    }

    private void End()
    {
        _busy = false;
        Progress.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        SetActionsEnabled(true);
        _cts?.Dispose();
        _cts = null;
    }

    private void SetActionsEnabled(bool enabled)
    {
        SaveButton.IsEnabled = enabled;
        PullButton.IsEnabled = enabled;
        PushButton.IsEnabled = enabled;
        TestButton.IsEnabled = enabled;
        ReadBranchesButton.IsEnabled = enabled;
        RepoBox.IsEnabled = enabled;
        BranchBox.IsEnabled = enabled;
        AuthBox.IsEnabled = enabled;
        UsernameBox.IsEnabled = enabled;
        TokenBox.IsEnabled = enabled;
        IncludeAll.IsEnabled = enabled;
    }

    private void ShowOutcome(SessionSyncOutcome outcome, string caption)
    {
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(caption)) notes.Add(caption);
        if (outcome.Warnings.Count > 0 && caption.Length == 0)
            notes.Add(string.Join(" ", outcome.Warnings.Take(4)));
        if (outcome.AuthenticationFailed)
            notes.Add("No credential was accepted. Check the token's scope, or sign in with the Git credential manager.");
        ShowMessage(outcome.Summary, string.Join(" ", notes), outcome.Ok, outcome.Detail);
    }

    private void ShowMessage(string title, string caption, bool ok, string detail = "")
    {
        StatusTitle.Text = title;
        if (ok) StatusTitle.ClearValue(TextBlock.ForegroundProperty);
        else if (TryFindResource("DangerBrush") is Brush danger) StatusTitle.Foreground = danger;
        StatusCaption.Text = caption;
        DetailBox.Text = detail ?? "";
        DetailExpander.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        // A failure opens its log: the summary is the sentence, and the commands below it are the evidence.
        DetailExpander.IsExpanded = !ok && !string.IsNullOrWhiteSpace(detail);
    }

    private sealed class AuthChoice
    {
        internal AuthChoice(string value, string label, string hint) { Value = value; Label = label; Hint = hint; }
        public string Value { get; }
        public string Label { get; }
        public string Hint { get; }
    }

    private sealed class ConversationRow
    {
        internal ConversationRow(ChatSessionState session)
        {
            Title = string.IsNullOrWhiteSpace(session.Title) ? "New chat" : session.Title;
            var turns = session.Turns?.Count ?? 0;
            var messages = session.Turns?.Sum(turn => turn.Messages?.Count ?? 0) ?? 0;
            var backend = string.Equals(session.ExecutionBackend, "claude", StringComparison.OrdinalIgnoreCase) ? "Claude" : "LiteLLM";
            var folders = session.ExtraRoots?.Count ?? 0;
            Meta = turns + (turns == 1 ? " turn" : " turns") + " · " + messages + (messages == 1 ? " message" : " messages")
                + " · " + backend + " · updated " + session.UpdatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                + (folders > 0 ? " · " + folders + (folders == 1 ? " added folder" : " added folders") : "");
        }

        public string Title { get; }
        public string Meta { get; }
    }
}
