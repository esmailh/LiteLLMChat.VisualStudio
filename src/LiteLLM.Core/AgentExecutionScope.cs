using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

/// <summary>A delegated execution can narrow its parent's permissions, never widen them. This initial
/// scope defaults to read-only; commands cannot be made safe by inspecting their tool names.</summary>
public sealed class AgentExecutionScope
{
    public const int DefaultMaxToolCalls = 24;
    public const int DefaultMaxContextChars = 120000;

    private static readonly HashSet<string> SafeTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_file", "list_files", "search_files", "get_current_file_path", "get_selected_text",
        "get_solution_name", "get_project_name", "load_skill", "read_skill_file"
    };

    private readonly HashSet<string> _allowedTools;
    private static readonly string[] FileWriteTools = { "apply_patch", "create_file", "replace_string_in_file", "multi_replace_string_in_file", "create_directory" };
    private int _toolCallsUsed;

    public AgentExecutionScope(string workflowId, string taskId, string agentId,
        IEnumerable<string>? allowedToolNames = null, IEnumerable<string>? parentAllowedToolNames = null,
        int maxToolCalls = DefaultMaxToolCalls, int maxContextChars = DefaultMaxContextChars,
        string? instructions = null, IEnumerable<string>? skillNames = null, AgentWorkspaceBinding? writableWorkspace = null)
    {
        WorkflowId = Identity(workflowId, nameof(workflowId));
        TaskId = Identity(taskId, nameof(taskId));
        AgentId = Identity(agentId, nameof(agentId));
        if (maxToolCalls < 0) throw new ArgumentOutOfRangeException(nameof(maxToolCalls));
        if (maxContextChars <= 0) throw new ArgumentOutOfRangeException(nameof(maxContextChars));
        MaxToolCalls = maxToolCalls;
        MaxContextChars = maxContextChars;
        Instructions = instructions ?? "";
        WritableWorkspace = writableWorkspace;
        SkillNames = new ReadOnlyCollection<string>((skillNames ?? Enumerable.Empty<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).ToList());

        // A missing parent list means no permission, not an unrestricted parent. Do not normalize names:
        // dispatch uses exact names, and a near match must never grant a permission.
        _allowedTools = new HashSet<string>(allowedToolNames ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        _allowedTools.IntersectWith(parentAllowedToolNames ?? Enumerable.Empty<string>());
        var ceiling = new HashSet<string>(SafeTools, StringComparer.Ordinal);
        if (writableWorkspace != null)
        {
            ceiling.UnionWith(FileWriteTools);
            ceiling.ExceptWith(new[] { "get_current_file_path", "get_selected_text", "get_solution_name", "get_project_name" });
        }
        _allowedTools.IntersectWith(ceiling);
        AllowedToolNames = new ReadOnlyCollection<string>(_allowedTools.OrderBy(name => name, StringComparer.Ordinal).ToList());
    }

    public string WorkflowId { get; }
    public string TaskId { get; }
    public string AgentId { get; }
    public bool IsReadOnly => WritableWorkspace == null;
    public AgentWorkspaceBinding? WritableWorkspace { get; }
    public IReadOnlyList<string> AllowedToolNames { get; }
    public string Instructions { get; }
    public IReadOnlyList<string> SkillNames { get; }
    public int MaxToolCalls { get; }
    /// <summary>The harness must enforce this bound on the built request, including tool schemas.</summary>
    public int MaxContextChars { get; }
    public int ToolCallsUsed => Volatile.Read(ref _toolCallsUsed);

    public bool AllowsTool(string name) => name != null && _allowedTools.Contains(name);

    /// <summary>Reserve once immediately before dispatch, on serial and batch paths alike. Filtering
    /// definitions is not enforcement, and a failed dispatched call still spends its reservation.</summary>
    public bool TryUseTool(string name, out string refusal)
    {
        if (!AllowsTool(name))
        {
            refusal = "Tool '" + name + "' is not allowed in this agent execution scope.";
            return false;
        }

        while (true)
        {
            var used = Volatile.Read(ref _toolCallsUsed);
            if (used >= MaxToolCalls)
            {
                refusal = "The agent execution scope's tool-call limit (" + MaxToolCalls + ") has been reached.";
                return false;
            }
            if (Interlocked.CompareExchange(ref _toolCallsUsed, used + 1, used) != used) continue;
            refusal = "";
            return true;
        }
    }

    public IReadOnlyList<ToolDefinition> FilterTools(IReadOnlyList<ToolDefinition> tools)
    {
        if (tools == null) throw new ArgumentNullException(nameof(tools));
        var result = new List<ToolDefinition>();
        foreach (var tool in tools)
        {
            if (tool == null || tool.Type != "function" || tool.Function == null) continue;
            var token = tool.Function["name"];
            if (token?.Type != JTokenType.String || !AllowsTool(token.Value<string>()!)) continue;
            // A filtered request must not hand the caller mutable aliases into the parent's definitions.
            result.Add(new ToolDefinition { Type = tool.Type, Function = (JObject)tool.Function.DeepClone() });
        }
        return result.AsReadOnly();
    }

    private static string Identity(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Execution identity must not be empty.", parameter);
        return value;
    }
}
