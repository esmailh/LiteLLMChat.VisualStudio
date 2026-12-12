using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LiteLLM.Core;

/// <summary>One Git invocation: the executable, the exact arguments, the folder it runs in, and the environment it
/// needs. Everything that decides <em>whether</em> a token is sent lives outside this type, so a test can assert on
/// the arguments without a process.</summary>
public sealed class SessionSyncCommand
{
    private static readonly IReadOnlyDictionary<string, string> EmptyEnvironment = new Dictionary<string, string>();

    public SessionSyncCommand(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment = null)
    {
        if (string.IsNullOrWhiteSpace(executable)) throw new ArgumentException("An executable is required.", nameof(executable));
        if (arguments == null) throw new ArgumentNullException(nameof(arguments));
        Executable = executable;
        Arguments = arguments;
        WorkingDirectory = workingDirectory ?? "";
        Environment = environment ?? EmptyEnvironment;
    }

    public string Executable { get; }
    public IReadOnlyList<string> Arguments { get; }
    public string WorkingDirectory { get; }
    public IReadOnlyDictionary<string, string> Environment { get; }
}

public delegate Task<CommandExecutionResult> SessionSyncExecutor(SessionSyncCommand command, TimeSpan timeout, CancellationToken token);

public sealed class SessionSyncOutcome
{
    public bool Ok { get; set; }
    public string Summary { get; set; } = "";
    /// <summary>Every command run, its exit code and its bounded output, with credentials redacted. This is what the
    /// Dashboard's detail pane shows, and it is why a failure can be explained without a second attempt.</summary>
    public string Detail { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Commit { get; set; } = "";
    public int Sessions { get; set; }
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public bool AuthenticationFailed { get; set; }
    public List<ChatSessionState> Imported { get; } = new List<ChatSessionState>();
    public List<string> Branches { get; } = new List<string>();
    public List<string> Warnings { get; } = new List<string>();
}

/// <summary>Conversation transfer over Git, run from a folder this feature owns under <c>%LOCALAPPDATA%</c>.
///
/// Two decisions shape it. The folder is a clone of its own, so a push can never touch the solution's working
/// tree; and every command names the repository explicitly, so authentication is decided per call instead of
/// being written into a remote URL where it would outlive the operation that needed it.
///
/// A branch is written as a complete snapshot: <c>sessions/</c> and its manifest are replaced, and nothing else
/// on the branch is staged. A push onto an existing branch adds one commit on top of it; a push onto a new branch
/// starts it empty, so a branch created for today does not inherit the conversations of the branch it replaced.</summary>
public sealed class SessionSyncClient
{
    private const int MaxLogChars = 12000;
    private const int MaxBranchList = 300;
    private static readonly Regex SecretHeader = new Regex(
        @"(?i)(authorization\s*:\s*(?:basic|bearer)\s+)[^\s]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SecretValue = new Regex(
        @"(?i)((?:token|password|oauth_token|access_token)\s*[=:]\s*)[^\s]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly SessionSyncExecutor _execute;
    private readonly Func<string, string> _resolve;
    private readonly StringBuilder _log = new StringBuilder();
    private string? _git;

    public SessionSyncClient(SessionSyncExecutor execute) : this(execute, new WindowsExecutableResolver().Resolve) { }

    public SessionSyncClient(SessionSyncExecutor execute, Func<string, string> resolve)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    /// <summary>Proves the address, the branch and the credentials without writing anything. Its branch list is
    /// also what fills the Dashboard's branch picker, so a timestamped branch from an earlier push stays findable.</summary>
    public Task<SessionSyncOutcome> TestAsync(SessionSyncOptions options, CancellationToken token) =>
        GuardAsync(() => InspectAsync(options, token));

    public Task<SessionSyncOutcome> PushAsync(SessionSyncOptions options, IReadOnlyList<ChatSessionState> sessions, CancellationToken token) =>
        GuardAsync(() => PushCoreAsync(options, sessions, token));

    public Task<SessionSyncOutcome> PullAsync(SessionSyncOptions options, CancellationToken token) =>
        GuardAsync(() => PullCoreAsync(options, token));

    private async Task<SessionSyncOutcome> InspectAsync(SessionSyncOptions? options, CancellationToken token)
    {
        var outcome = new SessionSyncOutcome { Branch = (options?.Branch ?? "").Trim() };
        if (!SessionSyncOptions.TryValidate(options, out var error)) return Fail(outcome, error, false);
        Directory.CreateDirectory(options!.WorkDirectory);
        var listing = await RunAsync(options, new[] { "ls-remote", "--heads", options.RepositoryUrl.Trim() }, token).ConfigureAwait(false);
        if (!Succeeded(listing)) return Fail(outcome, Describe(listing, "The repository could not be read."), IsAuthenticationFailure(listing));
        foreach (var line in (listing.StandardOutput ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var tab = line.IndexOf('\t');
            if (tab < 0 || outcome.Branches.Count >= MaxBranchList) continue;
            var reference = line.Substring(tab + 1).Trim();
            if (!reference.StartsWith("refs/heads/", StringComparison.Ordinal)) continue;
            outcome.Branches.Add(reference.Substring("refs/heads/".Length));
        }
        outcome.Branches.Sort(StringComparer.OrdinalIgnoreCase);
        outcome.Ok = true;
        outcome.Detail = Log();
        var existing = outcome.Branch.Length > 0 && outcome.Branches.Contains(outcome.Branch, StringComparer.Ordinal);
        outcome.Summary = outcome.Branch.Length > 0
            ? "Connected. " + outcome.Branches.Count + " branch(es); " + outcome.Branch
              + (existing ? " already exists." : " does not exist yet — a push will create it.")
            : "Connected. " + outcome.Branches.Count + " branch(es) on the repository.";
        return outcome;
    }

    private async Task<SessionSyncOutcome> PushCoreAsync(SessionSyncOptions? options, IReadOnlyList<ChatSessionState>? sessions, CancellationToken token)
    {
        var outcome = new SessionSyncOutcome();
        if (!SessionSyncOptions.TryValidate(options, out var error)) return Fail(outcome, error, false);
        if (sessions == null || sessions.Count == 0) return Fail(outcome, "There is no conversation to push.", false);
        outcome.Branch = string.IsNullOrWhiteSpace(options!.Branch) ? SessionSyncPack.DefaultBranch(DateTime.Now) : options.Branch.Trim();
        if (!SessionSyncPack.IsValidBranchName(outcome.Branch)) return Fail(outcome, "That is not a valid Git branch name.", false);

        Directory.CreateDirectory(options.WorkDirectory);
        var prepared = await PrepareAsync(options, token).ConfigureAwait(false);
        if (prepared.Length > 0) return Fail(outcome, prepared, false);

        var url = options.RepositoryUrl.Trim();
        var existing = await BranchExistsAsync(options, outcome.Branch, token).ConfigureAwait(false);
        if (existing.Error != null) return Fail(outcome, existing.Error, existing.Authentication);
        if (existing.Exists)
        {
            var fetch = await RunAsync(options, new[] { "fetch", "--quiet", "--no-tags", url, "refs/heads/" + outcome.Branch }, token).ConfigureAwait(false);
            if (!Succeeded(fetch)) return Fail(outcome, Describe(fetch, "The branch could not be read."), IsAuthenticationFailure(fetch));
            var checkout = await RunAsync(options, new[] { "checkout", "--quiet", "-f", "-B", outcome.Branch, "FETCH_HEAD" }, token).ConfigureAwait(false);
            if (!Succeeded(checkout)) return Fail(outcome, Describe(checkout, "The branch could not be checked out."), false);
        }
        else
        {
            // Detach first so a local branch left by an earlier attempt can be dropped, then start an empty history:
            // this push must not carry conversations that a previous, different branch wrote.
            await RunAsync(options, new[] { "checkout", "--quiet", "--detach" }, token).ConfigureAwait(false);
            await RunAsync(options, new[] { "branch", "-D", outcome.Branch }, token).ConfigureAwait(false);
            var orphan = await RunAsync(options, new[] { "checkout", "--quiet", "--orphan", outcome.Branch }, token).ConfigureAwait(false);
            if (!Succeeded(orphan)) return Fail(outcome, Describe(orphan, "The new branch could not be created."), false);
            var empty = await RunAsync(options, new[] { "read-tree", "--empty" }, token).ConfigureAwait(false);
            if (!Succeeded(empty)) return Fail(outcome, "The new branch could not be started empty.", false);
        }

        DeleteManagedFiles(options.WorkDirectory);
        var report = SessionSyncPack.Write(options.WorkDirectory, sessions, DateTime.UtcNow);
        outcome.Sessions = report.Sessions;
        var add = await RunAsync(options, new[] { "add", "-A", "--", SessionSyncPack.FolderName, SessionSyncPack.ManifestName }, token).ConfigureAwait(false);
        if (!Succeeded(add)) return Fail(outcome, Describe(add, "The conversation files could not be staged."), false);
        var diff = await RunAsync(options, new[] { "diff", "--cached", "--quiet" }, token).ConfigureAwait(false);
        var changed = diff.ExitCode == 1;
        if (!changed && diff.ExitCode != 0) return Fail(outcome, Describe(diff, "Git could not compare the staged files."), false);
        if (changed)
        {
            var commit = await RunAsync(options, new[]
            {
                "-c", "user.name=LiteLLM Chat", "-c", "user.email=litellm@localhost",
                "commit", "--quiet", "--no-verify", "-m", "Conversations (" + report.Sessions + ") from LiteLLM Chat"
            }, token).ConfigureAwait(false);
            if (!Succeeded(commit)) return Fail(outcome, Describe(commit, "The commit could not be created."), false);
        }

        var push = await RunAsync(options, new[] { "push", "--quiet", url, "HEAD:refs/heads/" + outcome.Branch }, token).ConfigureAwait(false);
        if (!Succeeded(push))
        {
            if (Text(push).IndexOf("rejected", StringComparison.OrdinalIgnoreCase) >= 0)
                return Fail(outcome, "The branch moved on the repository while this push was being prepared. Pull, then push again.", false);
            return Fail(outcome, Describe(push, "The branch could not be pushed."), IsAuthenticationFailure(push));
        }
        outcome.Commit = await QueryAsync(options, new[] { "rev-parse", "--short", "HEAD" }, token).ConfigureAwait(false);
        outcome.Ok = true;
        outcome.Detail = Log();
        outcome.Summary = (changed ? "Pushed " : "Already up to date: ") + report.Sessions + " conversation(s) to " + outcome.Branch
            + (changed && outcome.Commit.Length > 0 ? " · " + outcome.Commit : "");
        return outcome;
    }

    private async Task<SessionSyncOutcome> PullCoreAsync(SessionSyncOptions? options, CancellationToken token)
    {
        var outcome = new SessionSyncOutcome { Branch = (options?.Branch ?? "").Trim() };
        if (!SessionSyncOptions.TryValidate(options, out var error)) return Fail(outcome, error, false);
        if (outcome.Branch.Length == 0)
            return Fail(outcome, "Enter the branch to pull from, or pick one from the repository's branch list.", false);
        if (!SessionSyncPack.IsValidBranchName(outcome.Branch)) return Fail(outcome, "That is not a valid Git branch name.", false);

        Directory.CreateDirectory(options!.WorkDirectory);
        var prepared = await PrepareAsync(options, token).ConfigureAwait(false);
        if (prepared.Length > 0) return Fail(outcome, prepared, false);

        var url = options.RepositoryUrl.Trim();
        var existing = await BranchExistsAsync(options, outcome.Branch, token).ConfigureAwait(false);
        if (existing.Error != null) return Fail(outcome, existing.Error, existing.Authentication);
        if (!existing.Exists) return Fail(outcome, "The branch " + outcome.Branch + " was not found on the repository.", false);
        var fetch = await RunAsync(options, new[] { "fetch", "--quiet", "--no-tags", url, "refs/heads/" + outcome.Branch }, token).ConfigureAwait(false);
        if (!Succeeded(fetch)) return Fail(outcome, Describe(fetch, "The branch could not be read."), IsAuthenticationFailure(fetch));
        var checkout = await RunAsync(options, new[] { "checkout", "--quiet", "-f", "-B", outcome.Branch, "FETCH_HEAD" }, token).ConfigureAwait(false);
        if (!Succeeded(checkout)) return Fail(outcome, Describe(checkout, "The branch could not be checked out."), false);

        var pack = SessionSyncPack.Read(options.WorkDirectory);
        outcome.Imported.AddRange(pack.Sessions);
        outcome.Warnings.AddRange(pack.Problems);
        outcome.Sessions = pack.Sessions.Count;
        outcome.Detail = Log();
        if (pack.Sessions.Count == 0)
        {
            outcome.Summary = pack.Problems.Count == 0
                ? "The branch has no conversation files."
                : "The branch's conversation files could not be read.";
            return outcome;
        }
        outcome.Ok = true;
        outcome.Summary = "Read " + pack.Sessions.Count + " conversation(s) from " + outcome.Branch
            + (pack.Problems.Count > 0 ? " · " + pack.Problems.Count + " file(s) skipped" : "");
        return outcome;
    }

    private async Task<string> PrepareAsync(SessionSyncOptions options, CancellationToken token)
    {
        var gitDirectory = Path.Combine(options.WorkDirectory, ".git");
        if (File.Exists(gitDirectory))
            return "The sync folder links to another repository (a Git worktree). Choose a different folder.";
        if (!Directory.Exists(gitDirectory))
        {
            var init = await RunAsync(options, new[] { "init", "--quiet" }, token).ConfigureAwait(false);
            if (!Succeeded(init)) return Describe(init, "Git could not initialise the sync folder.");
            // The pack writes LF on purpose, so a checkout must not rewrite it and turn every pull into a diff.
            await RunAsync(options, new[] { "config", "core.autocrlf", "false" }, token).ConfigureAwait(false);
            await RunAsync(options, new[] { "config", "core.safecrlf", "false" }, token).ConfigureAwait(false);
        }
        // Best effort: the origin is a convenience for reading the folder by hand; every command still names the
        // repository explicitly, so a stale origin can never decide where a push goes.
        var url = options.RepositoryUrl.Trim();
        var setUrl = await RunAsync(options, new[] { "remote", "set-url", "origin", url }, token).ConfigureAwait(false);
        if (!Succeeded(setUrl)) await RunAsync(options, new[] { "remote", "add", "origin", url }, token).ConfigureAwait(false);
        return "";
    }

    private async Task<(bool Exists, string? Error, bool Authentication)> BranchExistsAsync(SessionSyncOptions options, string branch, CancellationToken token)
    {
        var listing = await RunAsync(options, new[] { "ls-remote", "--exit-code", "--heads", options.RepositoryUrl.Trim(), "refs/heads/" + branch }, token).ConfigureAwait(false);
        if (listing.Cancelled) return (false, "The operation was cancelled.", false);
        if (listing.TimedOut) return (false, "Git did not answer in time. Check the connection and try again.", false);
        if (listing.ExitCode == 0) return ((listing.StandardOutput ?? "").Trim().Length > 0, null, false);
        if (listing.ExitCode == 2) return (false, null, false);
        return (false, Describe(listing, "The repository could not be reached."), IsAuthenticationFailure(listing));
    }

    private async Task<CommandExecutionResult> RunAsync(SessionSyncOptions options, IReadOnlyList<string> arguments, CancellationToken token)
    {
        IReadOnlyList<string> effective = arguments;
        if (SessionSyncAuthModes.Normalize(options.Authentication) == SessionSyncAuthModes.Token)
        {
            // A header rather than a URL: a token inside the address would be written into .git/FETCH_HEAD by the
            // fetch that uses it, and reachable there by anything that reads the folder later.
            effective = new List<string>
            {
                "-c", "credential.helper=",
                "-c", "http.extraHeader=Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(options.Username + ":" + options.Token))
            }.Concat(arguments).ToList();
        }
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // A prompt with no window to appear in is a hang, and a hang is indistinguishable from a slow network.
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GCM_INTERACTIVE"] = "never"
        };
        if (SessionSyncAuthModes.Normalize(options.Authentication) == SessionSyncAuthModes.Ssh)
            environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";

        Note("$ git " + Redact(GitSupport.BuildCommandLine(effective)));
        var result = await _execute(new SessionSyncCommand(Git(), effective, options.WorkDirectory, environment), options.Timeout, token).ConfigureAwait(false);
        Note("  exit " + (result.ExitCode?.ToString() ?? "unavailable")
            + (result.TimedOut ? " · timed out" : result.Cancelled ? " · cancelled" : "")
            + " · " + result.Duration.TotalSeconds.ToString("0.0") + "s");
        Append(result.StandardError);
        Append(result.StandardOutput);
        return result;
    }

    private async Task<string> QueryAsync(SessionSyncOptions options, IReadOnlyList<string> arguments, CancellationToken token)
    {
        var result = await RunAsync(options, arguments, token).ConfigureAwait(false);
        return Succeeded(result) ? (result.StandardOutput ?? "").Trim() : "";
    }

    private async Task<SessionSyncOutcome> GuardAsync(Func<Task<SessionSyncOutcome>> run)
    {
        try { return await run().ConfigureAwait(false); }
        catch (Win32Exception) { return Fail(new SessionSyncOutcome(), "Git was not found. Install Git for Windows, then try again.", false); }
        catch (OperationCanceledException) { return Fail(new SessionSyncOutcome(), "The operation was cancelled.", false); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        { return Fail(new SessionSyncOutcome(), "The sync folder could not be used: " + ex.Message, false); }
        catch (Exception ex) { return Fail(new SessionSyncOutcome(), "The operation failed: " + ex.Message, false); }
    }

    private SessionSyncOutcome Fail(SessionSyncOutcome outcome, string message, bool authenticationFailed)
    {
        outcome.Ok = false;
        outcome.Summary = message;
        outcome.AuthenticationFailed = authenticationFailed;
        outcome.Detail = Log();
        if (outcome.Detail.Length == 0) outcome.Detail = message;
        return outcome;
    }

    private string Git() => _git ??= _resolve("git.exe");

    private static void DeleteManagedFiles(string root)
    {
        var folder = Path.Combine(root, SessionSyncPack.FolderName);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        var manifest = Path.Combine(root, SessionSyncPack.ManifestName);
        if (File.Exists(manifest)) File.Delete(manifest);
    }

    private static bool Succeeded(CommandExecutionResult result) =>
        !result.TimedOut && !result.Cancelled && result.ExitCode == 0;

    private static bool IsAuthenticationFailure(CommandExecutionResult result) => GitSupport.IsAuthenticationFailure(Text(result));

    private static string Text(CommandExecutionResult result) =>
        ((result.StandardError ?? "") + "\n" + (result.StandardOutput ?? "")).Trim();

    private static string Describe(CommandExecutionResult result, string fallback)
    {
        if (result.Cancelled) return "The operation was cancelled.";
        if (result.TimedOut) return "Git did not finish in time. Check the connection and try again.";
        var text = Text(result);
        if (GitSupport.IsAuthenticationFailure(text))
            return "Git authentication failed. Check the token, or use the credential manager / SSH, then try again.";
        if (text.IndexOf("Repository not found", StringComparison.OrdinalIgnoreCase) >= 0)
            return "The repository was not found, or these credentials cannot see it.";
        if (text.IndexOf("could not resolve host", StringComparison.OrdinalIgnoreCase) >= 0)
            return "The repository host could not be reached. Check the address and the network.";
        var line = text.Replace("\r\n", "\n").Split('\n').Select(value => value.Trim()).FirstOrDefault(value => value.Length > 0);
        if (line != null) return Redact(line);
        return fallback + (result.ExitCode.HasValue ? " (exit " + result.ExitCode.Value + ")" : "");
    }

    private void Note(string line)
    {
        if (_log.Length >= MaxLogChars) return;
        if (_log.Length + line.Length > MaxLogChars) line = line.Substring(0, Math.Max(0, MaxLogChars - _log.Length));
        _log.AppendLine(line);
    }

    private void Append(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            Note("  " + Redact(line));
            if (_log.Length >= MaxLogChars) return;
        }
    }

    private string Log() => _log.ToString();

    private static string Redact(string value) => SecretValue.Replace(
        SecretHeader.Replace(GitSupport.RedactCredentials(value ?? ""), "$1***"), "$1***");
}
