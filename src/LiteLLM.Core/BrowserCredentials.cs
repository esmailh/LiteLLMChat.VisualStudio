using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

/// <summary>A sign-in kept for one web origin. Both fields are plaintext only in memory; on disk they are
/// DPAPI-protected for the current Windows account.</summary>
public sealed class BrowserCredential
{
    public string Origin { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>The small credential store for the agent's browser. It is deliberately not Chromium's password manager:
/// the browser is driven by automation, and the user asked for the username and password entered in that window to
/// be kept locally and filled again on the same origin. Keeping it beside the profile means deleting the profile's
/// folder or this file is all it takes to forget every saved sign-in. Only http and https origins are accepted, and
/// every lookup is an exact origin match, so a credential saved for one site is never offered to another.</summary>
public sealed class BrowserCredentialStore
{
    public const int MaxEntries = 50;

    private readonly string _path;
    private readonly ApiKeyProtector _protector;
    private readonly object _sync = new object();

    public BrowserCredentialStore(string? path = null, ApiKeyProtector? protector = null)
    {
        _path = string.IsNullOrEmpty(path) ? DefaultPath() : path!;
        _protector = protector ?? new ApiKeyProtector();
    }

    public string FilePath => _path;

    public static string DefaultPath(string? localAppData = null)
    {
        var root = string.IsNullOrEmpty(localAppData)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppData!;
        return System.IO.Path.Combine(root, "LiteLLM.VisualStudio", "browser-credentials.json");
    }

    /// <summary>The file sits beside the browser profile folder rather than inside it, where Chromium would never
    /// touch or remove it as part of its own profile bookkeeping.</summary>
    public static string PathForProfile(string? profileDirectory)
    {
        if (string.IsNullOrEmpty(profileDirectory)) return DefaultPath();
        var parent = System.IO.Path.GetDirectoryName(profileDirectory);
        return string.IsNullOrEmpty(parent) ? DefaultPath() : System.IO.Path.Combine(parent, "browser-credentials.json");
    }

    /// <summary>Canonical scheme://host[:port] for a page address or an already-origin string. Only web origins are
    /// accepted; file:, data: and other schemes have no login form this store should fill.</summary>
    public static bool TryOrigin(string? address, out string origin)
    {
        origin = "";
        if (string.IsNullOrWhiteSpace(address)) return false;
        if (!Uri.TryCreate(address!.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(uri.Host)) return false;
        var scheme = uri.Scheme.ToLowerInvariant();
        var host = uri.IdnHost.ToLowerInvariant();
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        origin = scheme + "://" + host + port;
        return true;
    }

    public BrowserCredential? Find(string? origin)
    {
        if (!TryOrigin(origin, out var canonical)) return null;
        lock (_sync)
        {
            var stored = Load()
                .Where(entry => string.Equals(entry.Origin, canonical, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.SavedUtc)
                .FirstOrDefault();
            if (stored == null) return null;
            try
            {
                var username = _protector.Unprotect(stored.Username);
                var password = _protector.Unprotect(stored.Password);
                if (username.Length == 0 || password.Length == 0) return null;
                return new BrowserCredential { Origin = canonical, Username = username, Password = password };
            }
            catch (Exception)
            {
                // A blob another Windows account protected, or one that was damaged, is simply not a usable sign-in.
                return null;
            }
        }
    }

    /// <summary>Saves one origin's username and password, replacing an earlier entry for that origin. A password-only
    /// form (a re-authentication prompt) passes an empty username and keeps the username already stored for it.</summary>
    public bool Save(string? origin, string? username, string? password)
    {
        if (!TryOrigin(origin, out var canonical)) return false;
        if (string.IsNullOrEmpty(password)) return false;
        lock (_sync)
        {
            var entries = Load();
            var existing = entries.FirstOrDefault(entry => string.Equals(entry.Origin, canonical, StringComparison.OrdinalIgnoreCase));
            var effectiveUser = string.IsNullOrEmpty(username) ? SafeUnprotect(existing?.Username) : username!;
            if (effectiveUser.Length == 0) return false;

            var protectedUsername = _protector.Protect(effectiveUser);
            var protectedPassword = _protector.Protect(password!);
            entries.RemoveAll(entry => string.Equals(entry.Origin, canonical, StringComparison.OrdinalIgnoreCase));
            entries.Add(new StoredCredential
            {
                Origin = canonical,
                Username = protectedUsername,
                Password = protectedPassword,
                SavedUtc = DateTime.UtcNow
            });
            if (entries.Count > MaxEntries)
                entries = entries.OrderByDescending(entry => entry.SavedUtc).Take(MaxEntries).ToList();

            var document = new JObject
            {
                ["version"] = 1,
                ["entries"] = new JArray(entries
                    .OrderByDescending(entry => entry.SavedUtc)
                    .Select(entry => new JObject
                    {
                        ["origin"] = entry.Origin,
                        ["username"] = entry.Username,
                        ["password"] = entry.Password,
                        ["savedUtc"] = entry.SavedUtc.ToString("o")
                    }))
            };

            var directory = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, document.ToString(Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(_path)) File.Replace(temporary, _path, null); else File.Move(temporary, _path);
            return true;
        }
    }

    private List<StoredCredential> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new List<StoredCredential>();
            if (!(JObject.Parse(File.ReadAllText(_path, Encoding.UTF8))["entries"] is JArray entries))
                return new List<StoredCredential>();
            var result = new List<StoredCredential>();
            foreach (var entry in entries.OfType<JObject>())
            {
                var originText = Text(entry, "origin");
                if (!TryOrigin(originText, out var origin)) continue;
                var username = Text(entry, "username");
                var password = Text(entry, "password");
                if (username.Length == 0 || password.Length == 0) continue;
                DateTime.TryParse(Text(entry, "savedUtc"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var saved);
                result.Add(new StoredCredential { Origin = origin, Username = username, Password = password, SavedUtc = saved });
            }
            return result;
        }
        catch (Exception)
        {
            // A damaged or unreadable file must not turn opening a page into a failed browser action.
            return new List<StoredCredential>();
        }
    }

    private string SafeUnprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        try { return _protector.Unprotect(value!); }
        catch (Exception) { return ""; }
    }

    private static string Text(JObject entry, string name)
    {
        var value = entry[name];
        return value != null && value.Type == JTokenType.String ? value.Value<string>() ?? "" : "";
    }

    private sealed class StoredCredential
    {
        public string Origin { get; set; } = "";
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public DateTime SavedUtc { get; set; }
    }
}
