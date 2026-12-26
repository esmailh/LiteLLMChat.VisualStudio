using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

/// <summary>A bounded investigation plan, not permission to execute commands or change files.
/// Roles describe the investigation; the execution scope still grants every tool permission.</summary>
public sealed class DelegationPlan
{
    public const int MaxJsonChars = 32000;
    public const int MaxTasks = 8;
    public const int MaxIdChars = 64;

    private static readonly HashSet<string> Roles = new HashSet<string>(StringComparer.Ordinal)
    {
        "explore", "planner", "security", "reviewer", "test"
    };

    private DelegationPlan(IEnumerable<DelegationTask> tasks)
    {
        Tasks = new ReadOnlyCollection<DelegationTask>(tasks.ToList());
    }

    public IReadOnlyList<DelegationTask> Tasks { get; }

    public static bool TryRead(string json, out DelegationPlan plan, out string error)
    {
        // A failure never exposes a partially validated graph to a scheduler.
        plan = new DelegationPlan(Array.Empty<DelegationTask>());
        error = "";
        if (json == null || string.IsNullOrWhiteSpace(json)) return Fail("The delegation plan must be a JSON object.", out error);
        if (json.Length > MaxJsonChars) return Fail("The delegation plan exceeds the 32000-character limit.", out error);
        if (HasComment(json)) return Fail("Comments are not allowed in a delegation plan.", out error);

        JObject root;
        try
        {
            using (var text = new StringReader(json))
            using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
            {
                var token = JToken.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    CommentHandling = CommentHandling.Load
                });
                if (!(token is JObject parsed)) return Fail("The delegation plan must be a JSON object.", out error);
                if (reader.Read()) return Fail("The delegation plan must contain exactly one JSON object.", out error);
                if (parsed.Descendants().Any(item => item.Type == JTokenType.Comment))
                    return Fail("Comments are not allowed in a delegation plan.", out error);
                root = parsed;
            }
        }
        catch (JsonException)
        {
            return Fail("The delegation plan is not valid JSON or exceeds the nesting limit.", out error);
        }

        if (!Fields(root, new[] { "tasks" }, "plan", out error)) return false;
        if (!(root["tasks"] is JArray taskArray) || taskArray.Count < 1 || taskArray.Count > MaxTasks)
            return Fail("The plan's tasks must be an array containing 1 to 8 tasks.", out error);

        var tasks = new List<DelegationTask>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < taskArray.Count; index++)
        {
            var location = "tasks[" + index + "]";
            if (!(taskArray[index] is JObject item)) return Fail(location + " must be an object.", out error);
            if (!Fields(item, new[] { "id", "title", "description", "role", "dependencies", "acceptanceCriteria" }, location, out error)) return false;
            if (!Text(item["id"], location + ".id", out var id, out error)) return false;
            if (id.Length > MaxIdChars || id != id.Trim())
                return Fail(location + ".id must contain 1 to 64 characters without surrounding whitespace.", out error);
            if (!ids.Add(id)) return Fail("Duplicate task id '" + id + "'.", out error);
            if (!Text(item["title"], location + ".title", out var title, out error)) return false;
            if (!Text(item["description"], location + ".description", out var description, out error)) return false;
            if (!Text(item["role"], location + ".role", out var role, out error)) return false;
            if (!Roles.Contains(role)) return Fail(location + ".role must be explore, planner, security, reviewer or test.", out error);
            if (!Texts(item["dependencies"], location + ".dependencies", out var dependencies, out error)) return false;
            if (!Texts(item["acceptanceCriteria"], location + ".acceptanceCriteria", out var criteria, out error)) return false;
            if (dependencies.Count != dependencies.Distinct(StringComparer.Ordinal).Count())
                return Fail(location + ".dependencies contains a duplicate task id.", out error);
            tasks.Add(new DelegationTask(id, title, description, role, dependencies, criteria));
        }

        foreach (var task in tasks)
        foreach (var dependency in task.Dependencies)
        {
            if (dependency == task.Id) return Fail("Task '" + task.Id + "' cannot depend on itself.", out error);
            if (!ids.Contains(dependency)) return Fail("Task '" + task.Id + "' has unknown dependency '" + dependency + "'.", out error);
        }

        // At most eight tasks: removing ready nodes is simpler to audit than an unbounded recursive walk.
        var completed = new HashSet<string>(StringComparer.Ordinal);
        while (completed.Count < tasks.Count)
        {
            var before = completed.Count;
            foreach (var task in tasks)
                if (task.Dependencies.All(completed.Contains)) completed.Add(task.Id);
            if (completed.Count == before) return Fail("The delegation plan contains a dependency cycle.", out error);
        }

        plan = new DelegationPlan(tasks);
        return true;
    }

    private static bool Fields(JObject item, string[] expected, string location, out string error)
    {
        foreach (var name in expected)
            if (item.Property(name, StringComparison.Ordinal) == null)
                return Fail(location + "." + name + " is required.", out error);
        foreach (var property in item.Properties())
            if (!expected.Contains(property.Name, StringComparer.Ordinal))
                return Fail(location + " has unknown field '" + property.Name + "'.", out error);
        error = "";
        return true;
    }

    private static bool Text(JToken? token, string location, out string value, out string error)
    {
        value = "";
        if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace(token.Value<string>()))
            return Fail(location + " must be a non-empty string.", out error);
        value = token.Value<string>()!;
        error = "";
        return true;
    }

    private static bool Texts(JToken? token, string location, out List<string> values, out string error)
    {
        values = new List<string>();
        if (!(token is JArray array)) return Fail(location + " must be an array of strings.", out error);
        for (var index = 0; index < array.Count; index++)
        {
            if (!Text(array[index], location + "[" + index + "]", out var value, out error)) return false;
            values.Add(value);
        }
        error = "";
        return true;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private static bool HasComment(string json)
    {
        // JObject discards comments between properties even with CommentHandling.Load. Inspect only
        // outside quoted strings so ordinary descriptions and URLs cannot be mistaken for comments.
        var quoted = false;
        for (var index = 0; index < json.Length; index++)
        {
            var character = json[index];
            if (quoted && character == '\\') { index++; continue; }
            if (character == '"') { quoted = !quoted; continue; }
            if (!quoted && character == '/' && index + 1 < json.Length &&
                (json[index + 1] == '/' || json[index + 1] == '*')) return true;
        }
        return false;
    }
}
