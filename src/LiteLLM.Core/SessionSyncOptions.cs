using System;
using System.IO;
using System.Security.Cryptography;

namespace LiteLLM.Core;

/// <summary>The three ways a Git remote can be authenticated here. Named rather than a bool because the choice
/// changes what is sent: the credential manager sends nothing, a token sends one header, SSH sends a key.</summary>
public static class SessionSyncAuthModes
{
    /// <summary>Whatever Git for Windows has already stored. The default, because it needs no secret here.</summary>
    public const string Credential = "credential";
    /// <summary>A personal access token, kept DPAPI-protected in settings and sent as one Basic header.</summary>
    public const string Token = "token";
    /// <summary>The machine's own SSH key. Non-interactive, so a passphrase-protected key cannot block a turn.</summary>
    public const string Ssh = "ssh";

    public static string Normalize(string? mode)
    {
        if (string.Equals(mode, Token, StringComparison.OrdinalIgnoreCase)) return Token;
        if (string.Equals(mode, Ssh, StringComparison.OrdinalIgnoreCase)) return Ssh;
        return Credential;
    }
}

/// <summary>What one push, pull or test needs: where the repository is, which branch, and how it authenticates.
/// Runtime only — the token is plaintext in memory and never in the settings file (<see cref="SessionSyncSecrets"/>
/// protects the copy that is written).</summary>
public sealed class SessionSyncOptions
{
    public string RepositoryUrl { get; set; } = "";
    /// <summary>Empty means "make a timestamped branch for this push".</summary>
    public string Branch { get; set; } = "";
    public string Authentication { get; set; } = SessionSyncAuthModes.Credential;
    public string Username { get; set; } = "";
    public string Token { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 300;
    public string WorkDirectory { get; set; } = DefaultWorkDirectory;

    public static string DefaultWorkDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteLLM.VisualStudio", "session-sync");

    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(30, Math.Min(3600, TimeoutSeconds)));

    public SessionSyncOptions Clone() => new SessionSyncOptions
    {
        RepositoryUrl = RepositoryUrl,
        Branch = Branch,
        Authentication = Authentication,
        Username = Username,
        Token = Token,
        TimeoutSeconds = TimeoutSeconds,
        WorkDirectory = WorkDirectory
    };

    /// <summary>Checks everything that can be checked before a process is started. Every refusal names the field it
    /// is about: a repository that silently does nothing is the failure this method exists to prevent.</summary>
    public static bool TryValidate(SessionSyncOptions? options, out string error)
    {
        error = "";
        if (options == null) { error = "No sync settings were given."; return false; }
        if (string.IsNullOrWhiteSpace(options.WorkDirectory) || !Path.IsPathRooted(options.WorkDirectory))
        { error = "The sync folder must be an absolute path."; return false; }
        var url = (options.RepositoryUrl ?? "").Trim();
        if (url.Length == 0) { error = "A repository address is required."; return false; }
        if (url.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '\0' }) >= 0)
        { error = "The repository address contains a space or control character."; return false; }
        if (!GitSupport.TryParseRemote(url, out var remote))
        { error = "Use an https://, ssh:// or git@host:path repository address."; return false; }
        // A URL that carries a password would be written into settings and into .git/config, so it is refused rather
        // than quietly stored. The token field is the supported way to send one.
        var scheme = url.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            var slash = url.IndexOf('/', scheme + 3);
            var authority = slash < 0 ? url.Substring(scheme + 3) : url.Substring(scheme + 3, slash - scheme - 3);
            if (authority.IndexOf('@') >= 0)
            { error = "Remove the username or token from the address; use the authentication fields instead."; return false; }
        }
        var auth = SessionSyncAuthModes.Normalize(options.Authentication);
        var web = remote.Protocol == "http" || remote.Protocol == "https";
        if (auth == SessionSyncAuthModes.Token)
        {
            if (!web) { error = "Token authentication needs an https:// or http:// address."; return false; }
            if (string.IsNullOrWhiteSpace(options.Username)) { error = "A username is required with a token."; return false; }
            if (string.IsNullOrEmpty(options.Token)) { error = "A token is required for token authentication."; return false; }
        }
        else if (auth == SessionSyncAuthModes.Ssh)
        {
            if (remote.Protocol != "ssh") { error = "SSH authentication needs an ssh:// or git@host:path address."; return false; }
        }
        else if (!web) { error = "The Git credential manager handles https:// addresses; use the token fields for another kind."; return false; }
        if (!string.IsNullOrWhiteSpace(options.Branch) && !SessionSyncPack.IsValidBranchName(options.Branch.Trim()))
        { error = "That is not a valid Git branch name."; return false; }
        return true;
    }
}

/// <summary>Keeps the token out of settings.json. Same DPAPI scope as the rest of the extension's secrets (the
/// current Windows user), and a value that cannot be unprotected is read as "no token" rather than crashing the
/// settings load — a settings file copied from another account must still open.</summary>
public static class SessionSyncSecrets
{
    public static string Protect(string? token) =>
        string.IsNullOrEmpty(token) ? "" : new ApiKeyProtector().Protect(token);

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        try { return new ApiKeyProtector().Unprotect(stored); }
        catch (Exception ex) when (ex is FormatException || ex is CryptographicException || ex is ArgumentException) { return ""; }
    }
}
