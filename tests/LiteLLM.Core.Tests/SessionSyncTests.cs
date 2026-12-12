using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class SessionSyncTests
{
    [Fact]
    public void DefaultBranchCarriesTheLocalDateAndTime()
    {
        var branch = SessionSyncPack.DefaultBranch(new DateTime(2026, 12, 3, 9, 5, 7));

        Assert.Equal("sessions/2026-12-03-09-05-07", branch);
        Assert.True(SessionSyncPack.IsValidBranchName(branch));
    }

    [Theory]
    [InlineData("sessions/today")]
    [InlineData("feature/x-2026")]
    [InlineData("a.b")]
    public void AcceptsOrdinaryBranchNames(string name) => Assert.True(SessionSyncPack.IsValidBranchName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("HEAD")]
    [InlineData("@")]
    [InlineData("-start")]
    [InlineData("a..b")]
    [InlineData("a b")]
    [InlineData("a~1")]
    [InlineData("a^")]
    [InlineData("a:1")]
    [InlineData("a?")]
    [InlineData("a*")]
    [InlineData("a[1]")]
    [InlineData("a\\b")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("/a")]
    [InlineData("a.")]
    [InlineData("a.lock")]
    [InlineData("a/.hidden")]
    [InlineData("a@{1}")]
    public void RefusesNamesGitWouldRefuse(string? name) => Assert.False(SessionSyncPack.IsValidBranchName(name));

    [Fact]
    public void PackWritesOneFilePerConversationAndAManifestWithLfEndings()
    {
        using (var folder = new TempFolder())
        {
            var older = Conversation("Older chat", new DateTime(2026, 12, 1, 8, 0, 0));
            var newer = Conversation("Newer chat", new DateTime(2026, 12, 2, 8, 0, 0));

            var report = SessionSyncPack.Write(folder.Path, new[] { older, newer }, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc));

            Assert.Equal(2, report.Sessions);
            var files = Directory.GetFiles(Path.Combine(folder.Path, SessionSyncPack.FolderName), "*.json").ToList();
            Assert.Equal(2, files.Count);
            Assert.True(File.Exists(Path.Combine(folder.Path, SessionSyncPack.ManifestName)));
            foreach (var file in files)
                Assert.DoesNotContain("\r", File.ReadAllText(file));
            var manifest = File.ReadAllText(Path.Combine(folder.Path, SessionSyncPack.ManifestName));
            Assert.DoesNotContain("\r", manifest);
            Assert.Contains("Newer chat", manifest);
            Assert.Contains(SessionSyncPack.Format, manifest);

            var read = SessionSyncPack.Read(folder.Path);
            Assert.Equal(2, read.Sessions.Count);
            Assert.Equal("Newer chat", read.Sessions[0].Title);
            Assert.Empty(read.Problems);
        }
    }

    [Fact]
    public void ReadSkipsADamagedFileAndSaysWhichOne()
    {
        using (var folder = new TempFolder())
        {
            SessionSyncPack.Write(folder.Path, new[] { Conversation("Good chat", DateTime.UtcNow) }, DateTime.UtcNow);
            var damaged = Path.Combine(folder.Path, SessionSyncPack.FolderName, "damaged.json");
            File.WriteAllText(damaged, "{ this is not json");

            var read = SessionSyncPack.Read(folder.Path);

            Assert.Single(read.Sessions);
            Assert.Equal("Good chat", read.Sessions[0].Title);
            var problem = Assert.Single(read.Problems);
            Assert.Contains("damaged.json", problem);
        }
    }

    [Fact]
    public void ReadTreatsAnInterruptedTurnAsCancelled()
    {
        using (var folder = new TempFolder())
        {
            var session = Conversation("Was running", DateTime.UtcNow);
            session.Turns[0].Status = ChatTurnStatus.Streaming;
            SessionSyncPack.Write(folder.Path, new[] { session }, DateTime.UtcNow);

            var read = SessionSyncPack.Read(folder.Path);

            Assert.Equal(ChatTurnStatus.Cancelled, Assert.Single(Assert.Single(read.Sessions).Turns).Status);
        }
    }

    [Fact]
    public void ReadBoundsWhatOneConversationMayCarry()
    {
        using (var folder = new TempFolder())
        {
            var session = Conversation("Too long", DateTime.UtcNow);
            var turn = session.Turns[0];
            for (var i = 0; i < ChatStateLimits.MaxMessagesPerTurn + 40; i++)
                turn.Messages.Add(new ChatMessage { Role = "user", Content = "message " + i });
            SessionSyncPack.Write(folder.Path, new[] { session }, DateTime.UtcNow);

            var read = SessionSyncPack.Read(folder.Path);

            Assert.True(Assert.Single(Assert.Single(read.Sessions).Turns).Messages.Count <= ChatStateLimits.MaxMessagesPerTurn);
        }
    }

    [Fact]
    public void MergeAddsNewConversationsAndKeepsANewerLocalCopy()
    {
        var local = Conversation("Local copy", new DateTime(2026, 12, 2, 10, 0, 0));
        var document = new ChatSessionDocument { ActiveSessionId = local.Id };
        document.Sessions.Add(local);
        var newer = Conversation("Remote is newer", new DateTime(2026, 12, 1, 10, 0, 0));
        newer.Id = local.Id;
        var added = Conversation("Only remote", new DateTime(2026, 12, 3, 10, 0, 0));

        var merged = SessionSyncPack.Merge(document, new[] { newer, added }, out var addedCount, out var updatedCount, out var skippedCount);

        Assert.Equal(1, merged);
        Assert.Equal(1, addedCount);
        Assert.Equal(0, updatedCount);
        Assert.Equal(0, skippedCount);
        Assert.Equal(2, document.Sessions.Count);
        Assert.Equal("Local copy", document.Sessions.Single(session => session.Id == local.Id).Title);
        Assert.Contains(document.Sessions, session => session.Title == "Only remote");
    }

    [Fact]
    public void MergeUpdatesWhenTheRemoteCopyIsNewerAndNeverRemovesALocalConversation()
    {
        var local = Conversation("Local copy", new DateTime(2026, 12, 1, 10, 0, 0));
        var untouched = Conversation("Local only", new DateTime(2026, 11, 1, 10, 0, 0));
        var document = new ChatSessionDocument { ActiveSessionId = local.Id };
        document.Sessions.Add(local);
        document.Sessions.Add(untouched);
        var remote = Conversation("Remote copy is newer", new DateTime(2026, 12, 2, 10, 0, 0));
        remote.Id = local.Id;

        SessionSyncPack.Merge(document, new[] { remote }, out var addedCount, out var updatedCount, out _);

        Assert.Equal(0, addedCount);
        Assert.Equal(1, updatedCount);
        Assert.Equal(2, document.Sessions.Count);
        Assert.Equal("Remote copy is newer", document.Sessions.Single(session => session.Id == local.Id).Title);
        Assert.Contains(document.Sessions, session => session.Id == untouched.Id);
    }

    [Fact]
    public void MergeRefusesAnImportThatWouldPushTheOldestLocalConversationOut()
    {
        var document = new ChatSessionDocument();
        for (var i = 0; i < ChatStateLimits.MaxSessions; i++)
        {
            var session = Conversation("Local " + i, new DateTime(2026, 1, 1).AddMinutes(i));
            document.Sessions.Add(session);
        }
        var incoming = Enumerable.Range(0, 3).Select(i => Conversation("Remote " + i, new DateTime(2026, 6, 1).AddMinutes(i))).ToList();

        SessionSyncPack.Merge(document, incoming, out var addedCount, out _, out var skippedCount);

        Assert.Equal(0, addedCount);
        Assert.Equal(3, skippedCount);
        Assert.Equal(ChatStateLimits.MaxSessions, document.Sessions.Count);
        Assert.DoesNotContain(document.Sessions, session => session.Title.StartsWith("Remote", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidationRefusesCredentialsInsideTheAddress()
    {
        var options = ValidOptions();
        options.RepositoryUrl = "https://user:secret@github.com/example/repo.git";

        Assert.False(SessionSyncOptions.TryValidate(options, out var error));
        Assert.Contains("authentication fields", error);
    }

    [Fact]
    public void ValidationRequiresAUsernameAndTokenForTokenAuthentication()
    {
        var options = ValidOptions();
        options.Authentication = SessionSyncAuthModes.Token;
        Assert.False(SessionSyncOptions.TryValidate(options, out var error));
        Assert.Contains("token", error, StringComparison.OrdinalIgnoreCase);

        options.Token = "abc";
        options.Username = "";
        Assert.False(SessionSyncOptions.TryValidate(options, out error));
        Assert.Contains("username", error, StringComparison.OrdinalIgnoreCase);

        options.Username = "x-access-token";
        Assert.True(SessionSyncOptions.TryValidate(options, out _));
    }

    [Fact]
    public void ValidationPairsTheAuthenticationModeWithTheAddressKind()
    {
        var options = ValidOptions();
        options.Authentication = SessionSyncAuthModes.Ssh;
        Assert.False(SessionSyncOptions.TryValidate(options, out var error));
        Assert.Contains("SSH", error);

        options.RepositoryUrl = "git@github.com:example/repo.git";
        Assert.True(SessionSyncOptions.TryValidate(options, out _));

        options.Authentication = SessionSyncAuthModes.Credential;
        Assert.False(SessionSyncOptions.TryValidate(options, out error));
        Assert.Contains("credential manager", error);
    }

    [Fact]
    public void ValidationRefusesAnInvalidBranchBeforeAnythingRuns()
    {
        var options = ValidOptions();
        options.Branch = "not a branch";

        Assert.False(SessionSyncOptions.TryValidate(options, out var error));
        Assert.Contains("branch", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenIsProtectedAtRestAndUnreadableCopiesReadAsNoToken()
    {
        var protectedToken = SessionSyncSecrets.Protect("ghp_example");

        Assert.NotEqual("ghp_example", protectedToken);
        Assert.Equal("ghp_example", SessionSyncSecrets.Unprotect(protectedToken));
        Assert.Equal("", SessionSyncSecrets.Unprotect("not-dpapi-data"));
        Assert.Equal("", SessionSyncSecrets.Protect(""));
    }

    [Fact]
    public async Task PushCreatesAnEmptyBranchWritesThePackAndPushesIt()
    {
        using (var folder = new TempFolder())
        {
            var git = new FakeGit(arguments =>
                arguments.Contains("ls-remote") && arguments.Contains("--exit-code") ? FakeGit.Result(2) : null);
            var client = new SessionSyncClient(git.Execute, _ => @"X:\git\git.exe");
            var options = ValidOptions(folder);
            var session = Conversation("Push me", DateTime.UtcNow);

            var outcome = await client.PushAsync(options, new[] { session }, CancellationToken.None);

            Assert.True(outcome.Ok, outcome.Summary + "\n" + outcome.Detail);
            Assert.StartsWith("sessions/", outcome.Branch);
            Assert.True(SessionSyncPack.IsValidBranchName(outcome.Branch));
            Assert.Equal(1, outcome.Sessions);
            Assert.Equal("abc1234", outcome.Commit);
            Assert.Contains("Pushed 1 conversation", outcome.Summary);
            Assert.True(File.Exists(Path.Combine(folder.Path, SessionSyncPack.ManifestName)));
            Assert.True(File.Exists(Path.Combine(folder.Path, SessionSyncPack.FolderName, session.Id.ToString("N") + ".json")));
            Assert.Contains(git.Commands, command => command.Arguments.Contains("--orphan"));
            Assert.Contains(git.Commands, command => command.Arguments[0] == "push" && command.Arguments.Contains("HEAD:refs/heads/" + outcome.Branch));
            Assert.All(git.Commands, command => Assert.Equal(folder.Path, command.WorkingDirectory));
        }
    }

    [Fact]
    public async Task PushOntoAnExistingBranchStartsFromItsTip()
    {
        using (var folder = new TempFolder())
        {
            var git = new FakeGit(arguments =>
                arguments.Contains("ls-remote") && arguments.Contains("--exit-code") ? FakeGit.Result(0, "0123456789abcdef\trefs/heads/main\n") : null);
            var client = new SessionSyncClient(git.Execute, _ => @"X:\git\git.exe");
            var options = ValidOptions(folder);
            options.Branch = "main";

            var outcome = await client.PushAsync(options, new[] { Conversation("Push me", DateTime.UtcNow) }, CancellationToken.None);

            Assert.True(outcome.Ok, outcome.Summary);
            Assert.Contains(git.Commands, command => command.Arguments[0] == "fetch" && command.Arguments.Contains("refs/heads/main"));
            Assert.Contains(git.Commands, command => command.Arguments.Contains("checkout") && command.Arguments.Contains("FETCH_HEAD"));
            Assert.DoesNotContain(git.Commands, command => command.Arguments.Contains("--orphan"));
        }
    }

    [Fact]
    public async Task ATokenIsSentAsAHeaderAndNeverAppearsInTheReport()
    {
        using (var folder = new TempFolder())
        {
            var git = new FakeGit(_ => null);
            var client = new SessionSyncClient(git.Execute, _ => @"X:\git\git.exe");
            var options = ValidOptions(folder);
            options.Branch = "sessions/test";
            options.Authentication = SessionSyncAuthModes.Token;
            options.Username = "x-access-token";
            options.Token = "s3cret-token-value";

            var outcome = await client.PushAsync(options, new[] { Conversation("Push me", DateTime.UtcNow) }, CancellationToken.None);

            Assert.True(outcome.Ok, outcome.Summary);
            var header = git.Commands.SelectMany(command => command.Arguments).First(argument => argument.StartsWith("http.extraHeader=", StringComparison.Ordinal));
            Assert.Contains("Basic ", header);
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:s3cret-token-value"));
            Assert.Contains(encoded, header);
            Assert.DoesNotContain("s3cret-token-value", outcome.Detail);
            Assert.DoesNotContain(encoded, outcome.Detail);
            Assert.All(git.Commands, command =>
            {
                Assert.Equal("0", command.Environment["GIT_TERMINAL_PROMPT"]);
                Assert.Equal("never", command.Environment["GCM_INTERACTIVE"]);
            });
        }
    }

    [Fact]
    public async Task AnAuthenticationFailureIsNamedAndNotRetried()
    {
        using (var folder = new TempFolder())
        {
            var git = new FakeGit(arguments => arguments.Contains("ls-remote")
                ? FakeGit.Result(128, "", "fatal: Authentication failed for 'https://github.com/example/repo.git'")
                : null);
            var client = new SessionSyncClient(git.Execute, _ => @"X:\git\git.exe");

            var outcome = await client.PushAsync(ValidOptions(folder), new[] { Conversation("Push me", DateTime.UtcNow) }, CancellationToken.None);

            Assert.False(outcome.Ok);
            Assert.True(outcome.AuthenticationFailed);
            Assert.Contains("authentication failed", outcome.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(git.Commands, command => command.Arguments[0] == "push");
        }
    }

    [Fact]
    public async Task PullReadsThePackAndReportsFilesItCouldNotRead()
    {
        using (var folder = new TempFolder())
        {
            var session = Conversation("Bring me back", DateTime.UtcNow);
            SessionSyncPack.Write(folder.Path, new[] { session }, DateTime.UtcNow);
            File.WriteAllText(Path.Combine(folder.Path, SessionSyncPack.FolderName, "broken.json"), "{{");
            var git = new FakeGit(arguments =>
                arguments.Contains("ls-remote") && arguments.Contains("--exit-code") ? FakeGit.Result(0, "abc\trefs/heads/sessions/test\n") : null);
            var client = new SessionSyncClient(git.Execute, _ => @"X:\git\git.exe");
            var options = ValidOptions(folder);
            options.Branch = "sessions/test";

            var outcome = await client.PullAsync(options, CancellationToken.None);

            Assert.True(outcome.Ok, outcome.Summary);
            Assert.Equal("Bring me back", Assert.Single(outcome.Imported).Title);
            Assert.Single(outcome.Warnings);
            Assert.Contains("1 file(s) skipped", outcome.Summary);
        }
    }

    [Fact]
    public async Task PullRefusesAnEmptyBranchAndAMissingBranch()
    {
        using (var folder = new TempFolder())
        {
            var client = new SessionSyncClient(new FakeGit(_ => null).Execute, _ => @"X:\git\git.exe");

            var noBranch = ValidOptions(folder);
            noBranch.Branch = "";
            var empty = await client.PullAsync(noBranch, CancellationToken.None);
            Assert.False(empty.Ok);
            Assert.Contains("branch to pull", empty.Summary);

            var options = ValidOptions(folder);
            options.Branch = "sessions/missing";
            var missing = await client.PullAsync(options, CancellationToken.None);
            Assert.False(missing.Ok);
            Assert.Contains("was not found", missing.Summary);
        }
    }

    [Fact]
    public async Task TestListsBranchesAndSaysWhetherTheNamedBranchExists()
    {
        using (var folder = new TempFolder())
        {
            var git = new FakeGit(arguments => arguments.Contains("ls-remote") && !arguments.Contains("--exit-code")
                ? FakeGit.Result(0, "1\trefs/heads/main\n2\trefs/heads/sessions/a\n")
                : null);
            var client = new SessionSyncClient(git.Execute, _ => @"X:\git\git.exe");
            var options = ValidOptions(folder);
            options.Branch = "sessions/a";

            var outcome = await client.TestAsync(options, CancellationToken.None);

            Assert.True(outcome.Ok);
            Assert.Equal(new[] { "main", "sessions/a" }, outcome.Branches);
            Assert.Contains("already exists", outcome.Summary);
        }
    }

    private static SessionSyncOptions ValidOptions(TempFolder? folder = null) => new SessionSyncOptions
    {
        RepositoryUrl = "https://github.com/example/conversations.git",
        Authentication = SessionSyncAuthModes.Credential,
        Branch = "sessions/test",
        WorkDirectory = folder?.Path ?? Path.Combine(Path.GetTempPath(), "litellm-sync-" + Guid.NewGuid().ToString("N"))
    };

    private static ChatSessionState Conversation(string title, DateTime updatedUtc)
    {
        var session = new ChatSessionState
        {
            Title = title,
            CreatedUtc = updatedUtc.AddHours(-1),
            UpdatedUtc = updatedUtc
        };
        var turn = new ChatTurnState { StartedUtc = updatedUtc.AddHours(-1), CompletedUtc = updatedUtc, Status = ChatTurnStatus.Complete };
        turn.Messages.Add(new ChatMessage { Role = "user", Content = "hello from " + title });
        turn.Messages.Add(new ChatMessage { Role = "assistant", Content = "answer for " + title });
        session.Turns.Add(turn);
        return session;
    }

    private sealed class FakeGit
    {
        private readonly Func<IReadOnlyList<string>, CommandExecutionResult?> _respond;

        internal FakeGit(Func<IReadOnlyList<string>, CommandExecutionResult?> respond) => _respond = respond;

        internal List<SessionSyncCommand> Commands { get; } = new List<SessionSyncCommand>();

        internal Task<CommandExecutionResult> Execute(SessionSyncCommand command, TimeSpan timeout, CancellationToken token)
        {
            Commands.Add(command);
            if (command.Arguments.Contains("rev-parse")) return Task.FromResult(Result(0, "abc1234\n"));
            if (command.Arguments.Contains("diff") && command.Arguments.Contains("--quiet")) return Task.FromResult(Result(1));
            return Task.FromResult(_respond(command.Arguments) ?? Result(0));
        }

        internal static CommandExecutionResult Result(int exitCode, string output = "", string error = "") =>
            new CommandExecutionResult { ExitCode = exitCode, StandardOutput = output, StandardError = error };
    }

    private sealed class TempFolder : IDisposable
    {
        internal TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "litellm-sync-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
