using System;
using System.Collections.Generic;
using System.Linq;

namespace LiteLLM.Core;

/// <summary>Bounds the number of skills that can enter one request. A conversation can still store at most
/// <see cref="ChatSessionStore.MaxSelectedSkills"/> names; this is the per-request ceiling that decides how many
/// of them (and how many toolbar loads in one turn) are actually sent to the model.</summary>
public static class SkillLimits
{
    public const int DefaultMaxSkillsPerRequest = 12;
    public const int MinSkillsPerRequest = 1;
    public const int MaxSkillsPerRequest = 24;

    public static int Clamp(int value)
    {
        // A saved settings file from before this limit existed deserializes to 0, which means "use the default".
        if (value == 0) return DefaultMaxSkillsPerRequest;
        return Math.Min(MaxSkillsPerRequest, Math.Max(MinSkillsPerRequest, value));
    }

    /// <summary>The selection cap the composer uses: never wider than the conversation's own stored limit, and
    /// narrower when the user lowered the per-request limit.</summary>
    public static int EffectiveSelectionLimit(int configured) =>
        Math.Min(ChatSessionStore.MaxSelectedSkills, Clamp(configured));

    public static string ScopeLabel(SkillScope scope) => scope == SkillScope.Project ? "project" : "personal";
}

public enum SkillLoadDecision
{
    Loaded,
    AlreadyLoaded,
    LimitReached
}

/// <summary>One turn's skill loading budget. It remembers which skills are already active in the request — either
/// injected by manual selection or returned by <c>load_skill</c> — so a repeated load does not inject the body a
/// second time and loading beyond the configured limit is refused with the names already used.</summary>
public sealed class SkillLoadBudget
{
    private sealed class LoadedEntry
    {
        public SkillInfo Skill { get; set; } = new SkillInfo();
        public string Text { get; set; } = "";
    }

    private readonly object _gate = new object();
    private readonly List<LoadedEntry> _loaded = new List<LoadedEntry>();

    public SkillLoadBudget(int maxSkills)
    {
        MaxSkills = SkillLimits.Clamp(maxSkills);
    }

    public int MaxSkills { get; }

    public int Count { get { lock (_gate) return _loaded.Count; } }

    public bool IsLoaded(string? name)
    {
        var wanted = (name ?? "").Trim();
        if (wanted.Length == 0) return false;
        lock (_gate)
            return _loaded.Any(entry => string.Equals(entry.Skill.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<string> LoadedNames
    {
        get { lock (_gate) return _loaded.Select(entry => entry.Skill.Name).ToList(); }
    }

    public SkillLoadDecision Reserve(SkillInfo skill, string text, out string error)
    {
        error = "";
        if (skill == null) { error = "There is no skill to reserve."; return SkillLoadDecision.LimitReached; }
        lock (_gate)
        {
            if (_loaded.Any(entry => string.Equals(entry.Skill.Name, skill.Name, StringComparison.OrdinalIgnoreCase)))
                return SkillLoadDecision.AlreadyLoaded;
            if (_loaded.Count >= MaxSkills)
            {
                error = LimitError(skill);
                return SkillLoadDecision.LimitReached;
            }
            _loaded.Add(new LoadedEntry { Skill = skill, Text = text ?? "" });
            return SkillLoadDecision.Loaded;
        }
    }

    /// <summary>The reason a skill would not fit, or empty when there is still room. Used before reading a body
    /// so a load beyond the limit does not touch the disk at all.</summary>
    public string LimitError(SkillInfo? skill)
    {
        lock (_gate)
        {
            if (_loaded.Count < MaxSkills) return "";
            var names = _loaded.Count == 0
                ? "none"
                : string.Join(", ", _loaded.Select(entry => entry.Skill.Name));
            var wanted = skill == null ? "the requested skill" : "'" + skill.Name + "'";
            return "The turn's skill limit of " + MaxSkills + " has been reached, so " + wanted +
                   " was not loaded. Already loaded this turn: " + names + ".";
        }
    }

    public IReadOnlyList<SkillGuidanceConflict> ConflictsInvolving(string? name)
    {
        var wanted = (name ?? "").Trim();
        if (wanted.Length == 0) return Array.Empty<SkillGuidanceConflict>();
        lock (_gate)
        {
            var current = _loaded.FirstOrDefault(entry =>
                string.Equals(entry.Skill.Name, wanted, StringComparison.OrdinalIgnoreCase));
            if (current == null) return Array.Empty<SkillGuidanceConflict>();
            var conflicts = new List<SkillGuidanceConflict>();
            foreach (var other in _loaded)
            {
                if (ReferenceEquals(other, current) ||
                    string.Equals(other.Skill.Name, current.Skill.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                conflicts.AddRange(SkillConflictDetector.Detect(new[]
                {
                    new KeyValuePair<SkillInfo, string>(current.Skill, current.Text),
                    new KeyValuePair<SkillInfo, string>(other.Skill, other.Text)
                }));
            }
            return conflicts;
        }
    }
}
