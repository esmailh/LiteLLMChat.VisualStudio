using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LiteLLM.Core;

/// <summary>An explicit contradiction detected between two loaded or selected skills. The pair is reported rather
/// than merged: a project skill outranks a personal one, and two same-priority skills are left for the request
/// (or the user) to resolve.</summary>
public sealed class SkillGuidanceConflict
{
    public string Topic { get; set; } = "";
    public SkillInfo First { get; set; } = new SkillInfo();
    public SkillInfo Second { get; set; } = new SkillInfo();

    public bool SamePriority => First.Scope == Second.Scope;

    public SkillInfo Preferred =>
        SamePriority ? First : (First.Scope == SkillScope.Project ? First : Second);

    public SkillInfo Other =>
        ReferenceEquals(Preferred, First) ? Second : First;

    public string Summary
    {
        get
        {
            if (SamePriority)
            {
                return "Skill conflict · '" + First.Name + "' and '" + Second.Name + "' (both " +
                       SkillLimits.ScopeLabel(First.Scope) + ") give opposite guidance on " + Topic +
                       ". They were not merged; follow the request where it decides or ask the user which applies.";
            }
            return "Skill conflict · '" + Preferred.Name + "' (" + SkillLimits.ScopeLabel(Preferred.Scope) +
                   ") takes precedence over '" + Other.Name + "' (" + SkillLimits.ScopeLabel(Other.Scope) +
                   ") on " + Topic + ".";
        }
    }
}

/// <summary>Conservative, deterministic detection for a small set of obvious contradictions. This is deliberately
/// not semantic analysis: it only recognises narrow, documented phrase pairs about common engineering choices
/// (mocking, interfaces/abstractions and whether tests are required), so it stays cheap and explainable. It reads
/// descriptions and instructions only as text and never treats either as executable guidance.</summary>
public static class SkillConflictDetector
{
    private sealed class Topic
    {
        public string Name { get; set; } = "";
        public string[] Negative { get; set; } = Array.Empty<string>();
        public string[] Positive { get; set; } = Array.Empty<string>();
    }

    private static readonly Topic[] Topics =
    {
        new Topic
        {
            Name = "mocking",
            Negative = new[]
            {
                "do not mock", "dont mock", "never mock", "avoid mocking", "avoid mocks", "avoid mock",
                "no mocking", "no mocks", "no mocking library", "do not use a mocking", "dont use a mocking",
                "do not use mocking", "without mocking", "hand roll fakes", "hand rolled fakes",
                "hand written fakes", "not use moq"
            },
            Positive = new[]
            {
                "use moq", "with moq", "mocking library", "mocking framework", "mock dependencies",
                "mock every dependency", "mock all dependencies", "mocking dependencies", "use mocking",
                "use a mocking", "nsubstitute", "mockito", "fake it easy", "fakeiteasy"
            }
        },
        new Topic
        {
            Name = "interfaces and abstractions",
            Negative = new[]
            {
                "avoid interfaces", "avoid unnecessary interfaces", "do not add interfaces",
                "dont add interfaces", "do not create interfaces", "do not define interfaces", "no interfaces",
                "avoid unnecessary abstractions", "avoid abstractions", "no unnecessary abstractions",
                "prefer concrete classes"
            },
            Positive = new[]
            {
                "interface for every dependency", "interface for each dependency",
                "interfaces for every dependency", "interfaces for all dependencies",
                "define an interface for", "always define an interface", "always use interfaces",
                "every dependency needs an interface", "wrap every dependency in an interface"
            }
        },
        new Topic
        {
            Name = "whether tests are required",
            Negative = new[]
            {
                "do not write tests", "dont write tests", "do not write unit tests", "dont write unit tests",
                "no unit tests", "avoid unit tests", "do not add tests", "do not add unit tests",
                "skip tests", "tests are not required", "no tests required"
            },
            Positive = new[]
            {
                "always write tests", "always write unit tests", "write unit tests for",
                "write tests for every", "every change needs a test", "every change must include a test",
                "add unit tests for every", "unit test every", "test every change"
            }
        }
    };

    public static IReadOnlyList<SkillGuidanceConflict> Detect(IEnumerable<KeyValuePair<SkillInfo, string>> skills)
    {
        var items = (skills ?? Array.Empty<KeyValuePair<SkillInfo, string>>())
            .Where(pair => pair.Key != null && !string.IsNullOrEmpty(pair.Key.Name))
            .Select(pair => new KeyValuePair<SkillInfo, string>(pair.Key, Normalize(pair.Value)))
            .ToList();
        var conflicts = new List<SkillGuidanceConflict>();
        for (var firstIndex = 0; firstIndex < items.Count; firstIndex++)
        {
            for (var secondIndex = firstIndex + 1; secondIndex < items.Count; secondIndex++)
            {
                var first = items[firstIndex];
                var second = items[secondIndex];
                if (string.Equals(first.Key.Name, second.Key.Name, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var topic in Topics)
                {
                    var firstPolarity = Polarity(first.Value, topic);
                    var secondPolarity = Polarity(second.Value, topic);
                    if (firstPolarity == 0 || secondPolarity == 0 || firstPolarity == secondPolarity) continue;
                    conflicts.Add(new SkillGuidanceConflict
                    {
                        Topic = topic.Name,
                        First = first.Key,
                        Second = second.Key
                    });
                }
            }
        }
        return conflicts;
    }

    public static string Combine(SkillInfo skill, string? body) =>
        (skill?.Description ?? "") + "\n" + (body ?? "");

    private static int Polarity(string normalizedText, Topic topic)
    {
        var padded = " " + normalizedText + " ";
        foreach (var phrase in topic.Negative)
            if (padded.IndexOf(" " + Normalize(phrase) + " ", StringComparison.Ordinal) >= 0) return -1;
        foreach (var phrase in topic.Positive)
            if (padded.IndexOf(" " + Normalize(phrase) + " ", StringComparison.Ordinal) >= 0) return 1;
        return 0;
    }

    /// <summary>Lowercase words separated by single spaces, apostrophes removed so "don't" and "dont" match the
    /// same phrase, and punctuation normalised so a bullet or a line break cannot hide a contradiction.</summary>
    private static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(text!.Length);
        var pendingSpace = false;
        foreach (var raw in text)
        {
            var c = char.ToLowerInvariant(raw);
            if (c == '\'') continue;
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSpace && builder.Length > 0) builder.Append(' ');
                builder.Append(c);
                pendingSpace = false;
            }
            else pendingSpace = true;
        }
        return builder.ToString();
    }
}
