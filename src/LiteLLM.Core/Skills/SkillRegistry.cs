using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LiteLLM.Core;

/// <summary>One directory the registry scans. Only its immediate children are considered: a folder is a skill
/// when it contains <c>SKILL.md</c>, and the scanner never walks a drive.</summary>
public sealed class SkillRoot
{
    public string Path { get; set; } = "";
    public SkillScope Scope { get; set; }
    public string Label { get; set; } = "";
    public int Precedence { get; set; }
}

/// <summary>Where to look, for whom. Built from <see cref="UserSettings"/> once per turn or per refresh, so the
/// registry itself carries no settings dependency and the tests can point it at temporary directories.</summary>
public sealed class SkillDiscoveryOptions
{
    public string? SolutionRoot { get; set; }
    public string PersonalDirectory { get; set; } = SkillLocations.DefaultPersonalDirectory;
    /// <summary>Absolute, or relative to the open solution.</summary>
    public string ProjectDirectory { get; set; } = SkillLocations.DefaultProjectDirectory;
    /// <summary>Also look in <c>.github/skills</c> and <c>.claude/skills</c> under the solution.</summary>
    public bool IncludeCompatibleLocations { get; set; } = true;
    /// <summary>Full paths of definitions the user turned off. Keyed by path, not name, so disabling one copy of
    /// a duplicate does not disable the other.</summary>
    public IReadOnlyCollection<string> DisabledPaths { get; set; } = Array.Empty<string>();

    public static SkillDiscoveryOptions FromSettings(UserSettings settings, string? solutionRoot)
    {
        var value = settings ?? new UserSettings();
        return new SkillDiscoveryOptions
        {
            SolutionRoot = solutionRoot,
            PersonalDirectory = string.IsNullOrWhiteSpace(value.SkillsPersonalDirectory)
                ? SkillLocations.DefaultPersonalDirectory
                : value.SkillsPersonalDirectory,
            ProjectDirectory = string.IsNullOrWhiteSpace(value.SkillsProjectDirectory)
                ? SkillLocations.DefaultProjectDirectory
                : value.SkillsProjectDirectory,
            IncludeCompatibleLocations = value.SkillsIncludeCompatibleLocations,
            DisabledPaths = value.DisabledSkillPaths ?? new List<string>()
        };
    }
}

public static class SkillLocations
{
    public const string DefaultProjectDirectory = ".agents/skills";
    public const string GitHubDirectory = ".github/skills";
    public const string ClaudeDirectory = ".claude/skills";

    /// <summary>Under the profile, not under LocalApplicationData: a skill is the user's document, and one that
    /// follows them between machines through a synced profile or a dotfiles repository is the point.</summary>
    public static string DefaultPersonalDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".llm123", "skills");

    public static string ResolveProjectDirectory(string? solutionRoot, string configured)
    {
        var directory = string.IsNullOrWhiteSpace(configured) ? DefaultProjectDirectory : configured.Trim();
        if (string.IsNullOrWhiteSpace(solutionRoot)) return "";
        try
        {
            return Path.GetFullPath(Path.IsPathRooted(directory) ? directory : Path.Combine(solutionRoot!, directory));
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>The roots in precedence order, highest first. The configured project directory comes first, then
    /// the compatible locations, then the personal directory. Paths are de-duplicated so a user who set the
    /// project directory to <c>.claude/skills</c> does not see every skill twice.</summary>
    public static List<SkillRoot> Roots(SkillDiscoveryOptions options)
    {
        var roots = new List<SkillRoot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, SkillScope scope, string label)
        {
            var key = SkillRegistry.PathKey(path);
            if (key.Length == 0 || !seen.Add(key)) return;
            roots.Add(new SkillRoot { Path = path, Scope = scope, Label = label, Precedence = roots.Count });
        }

        var project = ResolveProjectDirectory(options.SolutionRoot, options.ProjectDirectory);
        if (project.Length > 0)
            Add(project, SkillScope.Project, "Project · " + ProjectLabel(options.SolutionRoot, project, options.ProjectDirectory));

        if (options.IncludeCompatibleLocations && !string.IsNullOrWhiteSpace(options.SolutionRoot))
        {
            foreach (var (relative, label) in new[]
                     {
                         (GitHubDirectory, "Project · " + GitHubDirectory),
                         (ClaudeDirectory, "Project · " + ClaudeDirectory)
                     })
            {
                var path = ResolveProjectDirectory(options.SolutionRoot, relative);
                if (path.Length > 0) Add(path, SkillScope.Project, label);
            }
        }

        var personal = string.IsNullOrWhiteSpace(options.PersonalDirectory)
            ? DefaultPersonalDirectory
            : options.PersonalDirectory.Trim();
        Add(personal, SkillScope.Personal, "Personal · " + DisplayPath(personal));
        return roots;
    }

    private static string ProjectLabel(string? solutionRoot, string full, string configured)
    {
        var display = string.IsNullOrWhiteSpace(configured) ? DefaultProjectDirectory : configured.Trim();
        return DisplayPath(display);
    }

    public static string DisplayPath(string path) => (path ?? "").Replace('\\', '/');
}

public sealed class SkillConflict
{
    public string Name { get; set; } = "";
    public SkillInfo Winner { get; set; } = new SkillInfo();
    public List<SkillInfo> Others { get; set; } = new List<SkillInfo>();
    public string Summary =>
        "Skill conflict · '" + Name + "' is defined " + (Others.Count + 1) + " times; " +
        SkillLocations.DisplayPath(Winner.Directory) + " is used";
}

/// <summary>One scan's result. <see cref="Effective"/> is the deterministic answer to "which skills does this
/// turn have"; <see cref="All"/> keeps every definition so the Dashboard can show what lost and why.</summary>
public sealed class SkillRegistrySnapshot
{
    public static SkillRegistrySnapshot Empty { get; } = new SkillRegistrySnapshot
    {
        All = Array.Empty<SkillInfo>(),
        Effective = Array.Empty<SkillInfo>(),
        Conflicts = Array.Empty<SkillConflict>(),
        Problems = Array.Empty<string>(),
        ScannedUtc = DateTime.MinValue
    };

    public IReadOnlyList<SkillInfo> All { get; set; } = Array.Empty<SkillInfo>();
    public IReadOnlyList<SkillInfo> Effective { get; set; } = Array.Empty<SkillInfo>();
    public IReadOnlyList<SkillConflict> Conflicts { get; set; } = Array.Empty<SkillConflict>();
    /// <summary>Roots that could not be read. A skill's own problem is on <see cref="SkillInfo.Error"/> instead.</summary>
    public IReadOnlyList<string> Problems { get; set; } = Array.Empty<string>();
    public DateTime ScannedUtc { get; set; }

    public SkillInfo? Find(string? name)
    {
        var wanted = (name ?? "").Trim();
        if (wanted.Length == 0) return null;
        return Effective.FirstOrDefault(skill => string.Equals(skill.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Exact matches first, then names that start with the token. Both are ordered deterministically.</summary>
    public IReadOnlyList<SkillInfo> Match(string? token)
    {
        var wanted = (token ?? "").Trim();
        if (wanted.Length == 0) return Array.Empty<SkillInfo>();
        var exact = Effective.Where(skill => string.Equals(skill.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0) return exact;
        return Effective
            .Where(skill => skill.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>What the in-process cache currently holds. Exposed for diagnostics and tests; the Dashboard never
/// shows raw file contents.</summary>
public sealed class SkillCacheStats
{
    public int CachedSkills { get; set; }
    public int CachedResources { get; set; }
    public long CachedResourceChars { get; set; }
    /// <summary>How many times a <c>SKILL.md</c> file has actually been parsed by this registry. Unchanged
    /// refreshes and cached body reads do not increase it.</summary>
    public int SkillMdParses { get; set; }
    /// <summary>How many times a resource file has actually been read from disk into the content cache.</summary>
    public int ResourceReads { get; set; }
}

/// <summary>Discovers and validates skills. The registry knows nothing about a harness, a model or a tool: it
/// answers which definitions exist and which one a name means, and the backend decides how to use them.
///
/// One cache lives here and is extended rather than duplicated. A snapshot is rebuilt from per-skill entries
/// keyed by scope plus canonical folder and <c>SKILL.md</c> path (never by name alone), so two projects with the
/// same skill name never share instructions. Unchanged entries keep their parsed metadata, body, resource
/// listing and loaded resource files; a changed skill invalidates only itself. Validation is metadata-based
/// (length, last-write time, directory stamps) and does not depend on filesystem watcher notifications, which
/// can be lost. All cache access is serialized through one lock so a read can never observe a half-invalidated
/// entry, and both entries and resource contents are bounded LRU caches that are cleared on <see cref="Dispose"/>.</summary>
public sealed class SkillRegistry : IDisposable
{
    public const int MaxResourcesPerSkill = 200;
    public const int MaxResourceDepth = 6;
    /// <summary>Upper bound for per-skill cached definitions. The snapshot itself may contain more discovered
    /// definitions; this bound applies to the parsed metadata/body/resource-list cache.</summary>
    public const int MaxCachedSkills = 256;
    public const int MaxCachedResources = 256;
    public const long MaxCachedResourceChars = 4L * 1024 * 1024;

    private readonly object _gate = new object();
    private SkillRegistrySnapshot _snapshot = SkillRegistrySnapshot.Empty;
    private string? _signature;
    private readonly Dictionary<string, SkillCacheEntry> _entries = new Dictionary<string, SkillCacheEntry>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedResource> _resourceContents = new Dictionary<string, CachedResource>(StringComparer.OrdinalIgnoreCase);
    private long _resourceChars;
    private long _useCounter;
    private int _skillMdParses;
    private int _resourceReads;
    private bool _disposed;

    public SkillRegistrySnapshot Snapshot { get { lock (_gate) return _snapshot; } }

    public SkillCacheStats CacheStats
    {
        get
        {
            lock (_gate)
            {
                return new SkillCacheStats
                {
                    CachedSkills = _entries.Count,
                    CachedResources = _resourceContents.Count,
                    CachedResourceChars = _resourceChars,
                    SkillMdParses = _skillMdParses,
                    ResourceReads = _resourceReads
                };
            }
        }
    }

    public SkillRegistrySnapshot Refresh(SkillDiscoveryOptions options, CancellationToken token = default)
    {
        options ??= new SkillDiscoveryOptions();
        lock (_gate)
        {
            ThrowIfDisposed();
            token.ThrowIfCancellationRequested();
            var roots = SkillLocations.Roots(options);
            var disabled = DisabledSet(options.DisabledPaths);
            var signature = Signature(roots, disabled);
            // An unchanged signature still has to notice a resource file added, removed or edited inside an
            // existing skill folder. Directory stamps detect additions/removals and file stamps detect edits,
            // without re-parsing SKILL.md or re-enumerating resources unless something actually moved.
            if (signature != null && _signature != null && string.Equals(signature, _signature, StringComparison.Ordinal))
            {
                if (!AnyResourcesChanged(_snapshot, token)) return _snapshot;
            }

            var all = new List<SkillInfo>();
            var problems = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(root.Path)) continue;
                if (!SafeDirectoryExists(root.Path))
                {
                    if (Directory.Exists(root.Path))
                        problems.Add(root.Label + ": the directory could not be read.");
                    else if (File.Exists(root.Path))
                        problems.Add(root.Label + ": the configured path is a file, not a directory.");
                    continue;
                }

                List<string> children;
                try { children = Directory.GetDirectories(root.Path).ToList(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    problems.Add(root.Label + ": " + SafeMessage(ex));
                    continue;
                }

                foreach (var directory in children.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    if (IsReparsePoint(directory))
                    {
                        problems.Add(root.Label + ": skipped '" + Path.GetFileName(directory) + "' because it is a link.");
                        continue;
                    }
                    var candidateSkillFile = Path.Combine(directory, "SKILL.md");
                    if (File.Exists(candidateSkillFile) && IsReparsePoint(candidateSkillFile))
                    {
                        problems.Add(root.Label + ": skipped '" + Path.GetFileName(directory) + "' because SKILL.md is a link.");
                        continue;
                    }
                    var info = Load(directory, root, disabled, token, seen);
                    if (info != null) all.Add(info);
                }
            }

            PruneUnseen(seen);
            TrimEntries(null);
            var effective = Resolve(all, out var conflicts);
            var snapshot = new SkillRegistrySnapshot
            {
                All = all,
                Effective = effective,
                Conflicts = conflicts,
                Problems = problems,
                ScannedUtc = DateTime.UtcNow
            };
            _snapshot = snapshot;
            _signature = signature;
            return snapshot;
        }
    }

    public Task<SkillRegistrySnapshot> RefreshAsync(SkillDiscoveryOptions options, CancellationToken token = default) =>
        Task.Run(() => Refresh(options, token), token);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _snapshot = SkillRegistrySnapshot.Empty;
            _signature = null;
            _entries.Clear();
            _resourceContents.Clear();
            _resourceChars = 0;
            _skillMdParses = 0;
            _resourceReads = 0;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SkillRegistry));
    }

    /// <summary>Full path with a trailing separator removed, used as the identity for enabled state and for
    /// comparing the same directory written two ways. Never throws: a malformed configured path is compared as
    /// the text it is rather than bringing a scan down.</summary>
    public static string PathKey(string? path)
    {
        var text = (path ?? "").Trim();
        if (text.Length == 0) return "";
        try { text = Path.GetFullPath(text); }
        catch (Exception) { return text.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        return text.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>The full paths of the configured roots, for the storage writer to prove it is not being asked to
    /// write somewhere else.</summary>
    public static IReadOnlyList<string> RootPaths(SkillDiscoveryOptions options) =>
        SkillLocations.Roots(options).Select(root => PathKey(root.Path)).Where(path => path.Length > 0).ToList();

    public static bool IsDirectChildOfAnyRoot(SkillDiscoveryOptions options, string directory)
    {
        var key = PathKey(directory);
        if (key.Length == 0) return false;
        foreach (var root in RootPaths(options))
        {
            if (string.Equals(PathKey(Path.GetDirectoryName(key) ?? ""), root, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ cache internals

    private static HashSet<string> DisabledSet(IReadOnlyCollection<string>? paths)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths ?? Array.Empty<string>())
        {
            var key = PathKey(path);
            if (key.Length > 0) set.Add(key);
        }
        return set;
    }

    private static string? Signature(IReadOnlyList<SkillRoot> roots, HashSet<string> disabled)
    {
        try
        {
            var text = new StringBuilder();
            foreach (var root in roots)
            {
                text.Append("root|").Append(PathKey(root.Path)).Append('|').Append(root.Scope).Append('|')
                    .Append(root.Precedence).Append('|').Append(root.Label).Append('\n');
                if (!Directory.Exists(root.Path)) continue;
                foreach (var directory in Directory.GetDirectories(root.Path).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    var link = IsReparsePoint(directory);
                    text.Append(PathKey(directory)).Append('|').Append(link ? "link" : "dir").Append('|');
                    if (link)
                    {
                        text.Append('\n');
                        continue;
                    }
                    var skill = Path.Combine(directory, "SKILL.md");
                    if (File.Exists(skill) && IsReparsePoint(skill)) text.Append("linked-skill-md");
                    else
                    {
                        var info = new FileInfo(skill);
                        if (info.Exists) text.Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
                        else text.Append("no-skill-md");
                    }
                    text.Append('\n');
                }
            }
            text.Append("disabled|");
            foreach (var path in disabled.OrderBy(value => value, StringComparer.OrdinalIgnoreCase)) text.Append(path).Append(';');
            return text.ToString();
        }
        catch (Exception)
        {
            // Any failure here is a reason to rescan, not a reason to reuse what is cached.
            return null;
        }
    }

    private static string IdentityKey(SkillScope scope, string directoryKey, string skillFileKey) =>
        (scope == SkillScope.Project ? "project" : "personal") + "|" +
        directoryKey.ToUpperInvariant() + "|" + skillFileKey.ToUpperInvariant();

    private sealed class SkillCacheEntry
    {
        public string Key { get; set; } = "";
        public SkillScope Scope { get; set; }
        public string Directory { get; set; } = "";
        public string SkillFilePath { get; set; } = "";
        public string FolderName { get; set; } = "";
        public bool Loaded { get; set; }
        public string SkillStamp { get; set; } = "";
        public long ContentLength { get; set; }
        public DateTime LastWriteUtc { get; set; }
        public SkillFrontmatter? Parsed { get; set; }
        public string ReadError { get; set; } = "";
        public string NameMismatchError { get; set; } = "";
        public List<SkillResourceInfo> Resources { get; } = new List<SkillResourceInfo>();
        public List<string> ResourceWarnings { get; } = new List<string>();
        public bool HasResourceListing { get; set; }
        public Dictionary<string, long> DirectoryStamps { get; } = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ResourceStamp> ResourceStamps { get; } = new Dictionary<string, ResourceStamp>(StringComparer.OrdinalIgnoreCase);
        public long LastUse { get; set; }
    }

    private readonly struct ResourceStamp
    {
        public ResourceStamp(long length, long lastWriteTicks)
        {
            Length = length;
            LastWriteTicks = lastWriteTicks;
        }

        public long Length { get; }
        public long LastWriteTicks { get; }
    }

    private sealed class CachedResource
    {
        public string Content { get; set; } = "";
        public long Length { get; set; }
        public long LastWriteTicks { get; set; }
        public long LastUse { get; set; }
    }

    private SkillCacheEntry CreateEntry(string key, SkillScope scope, string directory, string skillFile, string folder)
    {
        var entry = new SkillCacheEntry
        {
            Key = key,
            Scope = scope,
            Directory = directory,
            SkillFilePath = skillFile,
            FolderName = folder
        };
        _entries[key] = entry;
        TrimEntries(key);
        return entry;
    }

    private void Touch(SkillCacheEntry entry)
    {
        entry.LastUse = ++_useCounter;
    }

    private SkillInfo? Load(string directory, SkillRoot root, HashSet<string> disabled, CancellationToken token,
        HashSet<string> seen)
    {
        token.ThrowIfCancellationRequested();
        var directoryKey = PathKey(directory);
        if (directoryKey.Length == 0) return null;
        var skillFilePath = PathKey(Path.Combine(directoryKey, "SKILL.md"));
        if (skillFilePath.Length == 0 || !PathGuard.IsUnder(directoryKey, skillFilePath)) return null;
        if (!File.Exists(skillFilePath) || IsReparsePoint(skillFilePath)) return null;

        var folder = Path.GetFileName(directoryKey);
        if (string.IsNullOrEmpty(folder)) return null;
        var key = IdentityKey(root.Scope, directoryKey, skillFilePath);
        seen.Add(key);
        if (!_entries.TryGetValue(key, out var entry))
            entry = CreateEntry(key, root.Scope, directoryKey, skillFilePath, folder);
        Touch(entry);
        EnsureEntry(entry, skillFilePath, token);

        var info = new SkillInfo
        {
            Name = folder,
            Scope = root.Scope,
            Source = root.Label,
            Directory = directoryKey,
            SkillFilePath = skillFilePath,
            Enabled = !disabled.Contains(directoryKey),
            CacheOwner = this,
            CacheKey = key
        };
        ApplyEntry(info, entry);
        return info;
    }

    private void EnsureEntry(SkillCacheEntry entry, string skillFilePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsReparsePoint(entry.Directory))
        {
            MarkReadFailure(entry, "The skill folder is a link, so it was not read.");
            return;
        }
        FileInfo file;
        try { file = new FileInfo(skillFilePath); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
        {
            MarkReadFailure(entry, "SKILL.md could not be read: " + SafeMessage(ex));
            return;
        }

        if (!file.Exists)
        {
            MarkReadFailure(entry, "SKILL.md no longer exists.");
            return;
        }
        if (IsReparsePoint(skillFilePath))
        {
            MarkReadFailure(entry, "SKILL.md is a link, so it was not read.");
            return;
        }

        var stamp = file.Length + "|" + file.LastWriteTimeUtc.Ticks;
        if (entry.Loaded && string.Equals(entry.SkillStamp, stamp, StringComparison.Ordinal))
        {
            if (entry.HasResourceListing) ValidateResources(entry, token);
            else if (entry.Parsed != null && entry.Parsed.IsValid && entry.NameMismatchError.Length == 0)
                EnumerateResources(entry, token);
            return;
        }

        entry.SkillStamp = stamp;
        entry.ContentLength = file.Length;
        entry.LastWriteUtc = file.LastWriteTimeUtc;
        entry.Parsed = null;
        entry.ReadError = "";
        entry.NameMismatchError = "";
        ClearResources(entry);
        RemoveCachedResources(entry.Key);
        if (file.Length > SkillFrontmatter.MaxFileBytes)
        {
            entry.ReadError = "SKILL.md is " + file.Length + " bytes; the limit is " + SkillFrontmatter.MaxFileBytes + ".";
            entry.Loaded = true;
            return;
        }

        try
        {
            _skillMdParses++;
            entry.Parsed = SkillFrontmatter.Parse(File.ReadAllText(skillFilePath));
            if (entry.Parsed.IsValid &&
                !string.Equals(entry.Parsed.Name.Trim(), entry.FolderName, StringComparison.Ordinal))
            {
                entry.NameMismatchError = "The name '" + entry.Parsed.Name.Trim() + "' does not match the folder '" +
                                          entry.FolderName + "'. Rename the folder or the name field so they agree.";
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
        {
            entry.Parsed = null;
            entry.ReadError = "SKILL.md could not be read: " + SafeMessage(ex);
        }

        entry.Loaded = true;
        if (entry.Parsed != null && entry.Parsed.IsValid && entry.NameMismatchError.Length == 0)
            EnumerateResources(entry, token);
    }

    private void MarkReadFailure(SkillCacheEntry entry, string error)
    {
        entry.Loaded = true;
        entry.SkillStamp = "";
        entry.Parsed = null;
        entry.ReadError = error;
        entry.NameMismatchError = "";
        ClearResources(entry);
        RemoveCachedResources(entry.Key);
    }

    private static void ClearResources(SkillCacheEntry entry)
    {
        entry.Resources.Clear();
        entry.ResourceWarnings.Clear();
        entry.DirectoryStamps.Clear();
        entry.ResourceStamps.Clear();
        entry.HasResourceListing = false;
    }

    private static void ApplyEntry(SkillInfo info, SkillCacheEntry entry)
    {
        info.ContentLength = entry.ContentLength;
        info.LastWriteUtc = entry.LastWriteUtc;
        if (entry.Parsed != null)
        {
            var parsed = entry.Parsed;
            info.Name = string.IsNullOrWhiteSpace(parsed.Name) ? entry.FolderName : parsed.Name.Trim();
            info.Description = parsed.Description ?? "";
            info.License = parsed.License ?? "";
            info.Compatibility = parsed.Compatibility ?? "";
            info.AllowedTools = parsed.AllowedTools ?? "";
            info.Metadata = new Dictionary<string, string>(parsed.Metadata, StringComparer.OrdinalIgnoreCase);
        }
        else info.Name = entry.FolderName;

        if (entry.ReadError.Length > 0) { info.Error = entry.ReadError; return; }
        if (entry.Parsed != null && !entry.Parsed.IsValid) { info.Error = entry.Parsed.Error; return; }
        if (entry.NameMismatchError.Length > 0) { info.Error = entry.NameMismatchError; return; }

        info.Error = null;
        info.Resources = CloneResources(entry.Resources);
        info.Warnings = new List<string>(entry.ResourceWarnings);
    }

    private static List<SkillResourceInfo> CloneResources(List<SkillResourceInfo> resources) =>
        resources.Select(resource => new SkillResourceInfo
        {
            RelativePath = resource.RelativePath,
            Kind = resource.Kind,
            SizeBytes = resource.SizeBytes
        }).ToList();

    private static void SyncResources(SkillInfo skill, SkillCacheEntry entry)
    {
        skill.Resources = CloneResources(entry.Resources);
        skill.Warnings = new List<string>(entry.ResourceWarnings);
    }

    /// <summary>Re-lists resources when anything in the skill folder changed. Directory last-write stamps catch
    /// additions, removals and renames; per-file stamps catch edits that leave the directory stamp untouched.</summary>
    private bool ValidateResources(SkillCacheEntry entry, CancellationToken token)
    {
        if (!entry.HasResourceListing) return false;
        var changed = false;
        foreach (var pair in entry.DirectoryStamps)
        {
            token.ThrowIfCancellationRequested();
            var full = pair.Key.Length == 0
                ? entry.Directory
                : Path.Combine(entry.Directory, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                var directory = new DirectoryInfo(full);
                if (!directory.Exists || directory.LastWriteTimeUtc.Ticks != pair.Value) { changed = true; break; }
            }
            catch (Exception) { changed = true; break; }
        }
        if (!changed)
        {
            foreach (var pair in entry.ResourceStamps)
            {
                token.ThrowIfCancellationRequested();
                var full = Path.Combine(entry.Directory, pair.Key.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    var file = new FileInfo(full);
                    if (!file.Exists || file.Length != pair.Value.Length ||
                        file.LastWriteTimeUtc.Ticks != pair.Value.LastWriteTicks)
                    {
                        changed = true;
                        break;
                    }
                }
                catch (Exception) { changed = true; break; }
            }
        }
        if (changed) EnumerateResources(entry, token);
        return changed;
    }

    private bool AnyResourcesChanged(SkillRegistrySnapshot snapshot, CancellationToken token)
    {
        foreach (var skill in snapshot.All)
        {
            token.ThrowIfCancellationRequested();
            if (skill.CacheKey.Length == 0 || !_entries.TryGetValue(skill.CacheKey, out var entry)) return true;
            // The entry itself is read under the same lock as Refresh, so a cancelled scan cannot leave it torn.
            if (ValidateResources(entry, token)) return true;
        }
        return false;
    }

    private void EnumerateResources(SkillCacheEntry entry, CancellationToken token)
    {
        // Built off to the side and committed in one step: a cancelled or failed scan must not leave a partial
        // resource listing stamped as if it were complete.
        var result = new List<SkillResourceInfo>();
        var warnings = new List<string>();
        var directoryStamps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var resourceStamps = new Dictionary<string, ResourceStamp>(StringComparer.OrdinalIgnoreCase);
        var stop = false;
        var pending = new Stack<KeyValuePair<string, int>>();
        pending.Push(new KeyValuePair<string, int>(entry.Directory, 0));
        var pendingRelative = new Stack<string>();
        pendingRelative.Push("");
        while (pending.Count > 0 && !stop)
        {
            token.ThrowIfCancellationRequested();
            var current = pending.Pop();
            var relativeDirectory = pendingRelative.Pop();
            try
            {
                var directory = new DirectoryInfo(current.Key);
                if (directory.Exists)
                    directoryStamps[relativeDirectory] = directory.LastWriteTimeUtc.Ticks;
            }
            catch (Exception) { }

            List<string> entries;
            try { entries = Directory.GetFileSystemEntries(current.Key).ToList(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                warnings.Add("Some resources could not be listed: " + SafeMessage(ex));
                continue;
            }

            foreach (var path in entries)
            {
                token.ThrowIfCancellationRequested();
                if (IsReparsePoint(path)) continue;
                var name = Path.GetFileName(path);
                if (string.Equals(name, "SKILL.md", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(PathKey(Path.GetDirectoryName(path) ?? ""), entry.Directory, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = SkillLocations.DisplayPath(
                    path.Substring(entry.Directory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (Directory.Exists(path))
                {
                    if (current.Value + 1 < MaxResourceDepth)
                    {
                        pending.Push(new KeyValuePair<string, int>(path, current.Value + 1));
                        pendingRelative.Push(relative);
                    }
                    else warnings.Add("Resources nested deeper than " + MaxResourceDepth + " levels are not listed.");
                    continue;
                }

                if (result.Count >= MaxResourcesPerSkill)
                {
                    warnings.Add("Only the first " + MaxResourcesPerSkill + " resource files are listed.");
                    stop = true;
                    break;
                }

                // Shown to the model and drawn in the Dashboard, so it uses the separator both read as "/". The
                // read path accepts either; this only keeps the two from looking like different files.
                var kind = relative.Split('/', '\\')[0].ToLowerInvariant();
                if (kind != "references" && kind != "scripts" && kind != "assets") kind = "file";
                long size = 0;
                long ticks = 0;
                try
                {
                    var file = new FileInfo(path);
                    if (file.Exists)
                    {
                        size = file.Length;
                        ticks = file.LastWriteTimeUtc.Ticks;
                    }
                }
                catch (Exception) { }
                resourceStamps[relative] = new ResourceStamp(size, ticks);
                result.Add(new SkillResourceInfo { RelativePath = relative, Kind = kind, SizeBytes = size });
            }
        }
        result.Sort((left, right) => string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase));

        entry.Resources.Clear();
        entry.Resources.AddRange(result);
        entry.ResourceWarnings.Clear();
        entry.ResourceWarnings.AddRange(warnings);
        entry.DirectoryStamps.Clear();
        foreach (var pair in directoryStamps) entry.DirectoryStamps[pair.Key] = pair.Value;
        entry.ResourceStamps.Clear();
        foreach (var pair in resourceStamps) entry.ResourceStamps[pair.Key] = pair.Value;
        entry.HasResourceListing = true;
    }

    private void PruneUnseen(HashSet<string> seen)
    {
        foreach (var key in _entries.Keys.ToList())
        {
            if (seen.Contains(key)) continue;
            var entry = _entries[key];
            // A personal definition stays cached when its root is temporarily unreadable, because it is reused
            // across projects; a project entry that was not part of this scan belongs to another solution (or a
            // deleted folder) and must not linger.
            var exists = Directory.Exists(entry.Directory) && File.Exists(entry.SkillFilePath);
            if (entry.Scope == SkillScope.Project || !exists) RemoveEntry(key);
        }
    }

    private void RemoveEntry(string key)
    {
        _entries.Remove(key);
        RemoveCachedResources(key);
    }

    private void RemoveCachedResources(string entryKey)
    {
        var prefix = entryKey + "|";
        foreach (var resourceKey in _resourceContents.Keys.Where(value =>
                     value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (_resourceContents.TryGetValue(resourceKey, out var resource))
            {
                _resourceChars -= resource.Content.Length;
                _resourceContents.Remove(resourceKey);
            }
        }
        if (_resourceChars < 0) _resourceChars = 0;
    }

    private void TrimEntries(string? keepKey)
    {
        while (_entries.Count > MaxCachedSkills)
        {
            SkillCacheEntry? oldest = null;
            string? oldestKey = null;
            foreach (var pair in _entries)
            {
                if (string.Equals(pair.Key, keepKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (oldest == null || pair.Value.LastUse < oldest.LastUse)
                {
                    oldest = pair.Value;
                    oldestKey = pair.Key;
                }
            }
            if (oldestKey == null) break;
            RemoveEntry(oldestKey);
        }
    }

    private void TrimResources(string? keepKey)
    {
        while (_resourceContents.Count > MaxCachedResources || _resourceChars > MaxCachedResourceChars)
        {
            KeyValuePair<string, CachedResource>? oldest = null;
            foreach (var pair in _resourceContents)
            {
                if (string.Equals(pair.Key, keepKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (oldest == null || pair.Value.LastUse < oldest.Value.Value.LastUse) oldest = pair;
            }
            if (oldest == null) break;
            _resourceChars -= oldest.Value.Value.Content.Length;
            _resourceContents.Remove(oldest.Value.Key);
        }
        if (_resourceChars < 0) _resourceChars = 0;
    }

    private SkillCacheEntry? EnsureEntryForSkill(SkillInfo skill)
    {
        if (skill == null || !ReferenceEquals(skill.CacheOwner, this)) return null;
        var directory = PathKey(skill.Directory);
        var skillFile = PathKey(skill.SkillFilePath);
        if (directory.Length == 0 || skillFile.Length == 0 || !PathGuard.IsUnder(directory, skillFile)) return null;
        var folder = Path.GetFileName(directory);
        if (string.IsNullOrEmpty(folder)) return null;
        var key = IdentityKey(skill.Scope, directory, skillFile);
        if (!_entries.TryGetValue(key, out var entry))
            entry = CreateEntry(key, skill.Scope, directory, skillFile, folder);
        Touch(entry);
        EnsureEntry(entry, skillFile, CancellationToken.None);
        return entry;
    }

    /// <summary>Returns true when the cache owns this read (successfully or with an error). False sends the
    /// caller to the direct disk path used before the cache existed, which keeps manually built
    /// <see cref="SkillInfo"/> instances and tests working unchanged.</summary>
    internal bool TryReadCachedBody(SkillInfo skill, out string body, out bool truncated, out string error)
    {
        body = ""; truncated = false; error = "";
        if (skill == null) return false;
        lock (_gate)
        {
            if (_disposed) return false;
            var entry = EnsureEntryForSkill(skill);
            if (entry == null) return false;
            ValidateResources(entry, CancellationToken.None);
            SyncResources(skill, entry);
            if (entry.Parsed == null)
            {
                error = string.IsNullOrEmpty(entry.ReadError) ? "SKILL.md could not be read." : entry.ReadError;
                return true;
            }
            if (!entry.Parsed.IsValid)
            {
                error = entry.Parsed.Error ?? "SKILL.md is invalid.";
                return true;
            }
            if (!string.Equals(entry.Parsed.Name.Trim(), entry.FolderName, StringComparison.Ordinal))
            {
                error = "The name '" + entry.Parsed.Name.Trim() + "' does not match the folder '" + entry.FolderName + "'.";
                return true;
            }
            // A snapshot can outlive an edit to its SKILL.md: the cache has just parsed the newer file, so bring the
            // definition's metadata along instead of returning a new body beside an old description.
            skill.Name = entry.Parsed.Name.Trim();
            skill.Description = entry.Parsed.Description ?? "";
            skill.License = entry.Parsed.License ?? "";
            skill.Compatibility = entry.Parsed.Compatibility ?? "";
            skill.AllowedTools = entry.Parsed.AllowedTools ?? "";
            skill.Metadata = new Dictionary<string, string>(entry.Parsed.Metadata, StringComparer.OrdinalIgnoreCase);
            skill.ContentLength = entry.ContentLength;
            skill.LastWriteUtc = entry.LastWriteUtc;
            skill.Error = null;
            body = entry.Parsed.Body.Trim();
            if (body.Length > SkillContent.MaxBodyChars)
            {
                body = body.Substring(0, SkillContent.MaxBodyChars) + "\n\n… [skill instructions truncated]";
                truncated = true;
            }
            return true;
        }
    }

    internal bool TryReadCachedResource(SkillInfo skill, string relativePath, out string content,
        out string shownPath, out string error)
    {
        content = ""; shownPath = relativePath ?? ""; error = "";
        if (skill == null) return false;
        string full;
        try { full = PathGuard.Resolve(skill.Directory, relativePath ?? ""); }
        catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException ||
                                   ex is NotSupportedException || ex is PathTooLongException ||
                                   ex is System.Security.SecurityException)
        {
            error = "The path is outside the skill's directory, so it was not read.";
            return true;
        }

        lock (_gate)
        {
            if (_disposed) return false;
            var entry = EnsureEntryForSkill(skill);
            if (entry == null) return false;
            if (!PathGuard.IsUnder(entry.Directory, full))
            {
                error = "The path is outside the skill's directory, so it was not read.";
                return true;
            }
            try
            {
                if (Directory.Exists(full))
                {
                    error = "'" + shownPath + "' is a directory. Name a file inside it.";
                    return true;
                }
                if (!File.Exists(full))
                {
                    error = "The file '" + shownPath + "' does not exist in this skill.";
                    return true;
                }
                var info = new FileInfo(full);
                if (info.Length > SkillContent.MaxResourceBytes)
                {
                    error = "The file is " + info.Length + " bytes; the limit is " + SkillContent.MaxResourceBytes + ".";
                    return true;
                }

                var cacheKey = entry.Key + "|" + PathKey(full).ToUpperInvariant();
                var length = info.Length;
                var ticks = info.LastWriteTimeUtc.Ticks;
                if (_resourceContents.TryGetValue(cacheKey, out var cached) &&
                    cached.Length == length && cached.LastWriteTicks == ticks)
                {
                    cached.LastUse = ++_useCounter;
                    Touch(entry);
                    content = cached.Content;
                    shownPath = SkillLocations.DisplayPath(
                        full.Substring(entry.Directory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    return true;
                }

                _resourceReads++;
                var bytes = File.ReadAllBytes(full);
                if (LooksBinary(bytes))
                {
                    error = "The file '" + shownPath + "' looks like a binary file, so it was not read.";
                    return true;
                }
                content = Encoding.UTF8.GetString(bytes);
                if (content.Length > SkillContent.MaxResourceChars)
                    content = content.Substring(0, SkillContent.MaxResourceChars) + "\n… [file truncated]";
                if (PathGuard.IsUnder(entry.Directory, full))
                    shownPath = SkillLocations.DisplayPath(
                        full.Substring(entry.Directory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (_resourceContents.TryGetValue(cacheKey, out var existing)) _resourceChars -= existing.Content.Length;
                _resourceContents[cacheKey] = new CachedResource
                {
                    Content = content,
                    Length = length,
                    LastWriteTicks = ticks,
                    LastUse = ++_useCounter
                };
                _resourceChars += content.Length;
                TrimResources(cacheKey);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                error = "The file could not be read: " + SafeMessage(ex);
                return true;
            }
        }
    }

    private static bool LooksBinary(byte[] bytes)
    {
        var limit = Math.Min(bytes.Length, 8192);
        for (var index = 0; index < limit; index++)
            if (bytes[index] == 0) return true;
        return false;
    }

    /// <summary>Picks one winner per name and records every loser. The input is already in precedence order, and
    /// only a valid, enabled definition can win. The loser is marked rather than dropped so the Dashboard can
    /// show the path the user needs to change.</summary>
    private static List<SkillInfo> Resolve(List<SkillInfo> all, out List<SkillConflict> conflicts)
    {
        var effective = new List<SkillInfo>();
        var winners = new Dictionary<string, SkillInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var skill in all)
        {
            skill.Shadowed = false;
            skill.ShadowedBy = "";
            if (skill.Name.Length == 0) continue;
            if (skill.IsValid && skill.Enabled)
            {
                if (!winners.TryGetValue(skill.Name, out var winner))
                {
                    winners[skill.Name] = skill;
                    effective.Add(skill);
                }
                else
                {
                    skill.Shadowed = true;
                    skill.ShadowedBy = winner.Directory;
                }
            }
        }

        conflicts = new List<SkillConflict>();
        foreach (var group in all
                     .Where(skill => skill.IsValid && skill.Name.Length > 0)
                     .GroupBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() < 2 || !winners.TryGetValue(group.Key, out var winner)) continue;
            conflicts.Add(new SkillConflict
            {
                Name = group.Key,
                Winner = winner,
                Others = group.Where(skill => !ReferenceEquals(skill, winner)).ToList()
            });
        }

        effective.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
        return effective;
    }

    private static bool SafeDirectoryExists(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception) { return false; }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception) { return true; }
    }

    private static string SafeMessage(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
}
