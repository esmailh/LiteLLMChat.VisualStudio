using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class AgentExecutionScopeTests
{
    [Fact]
    public void MissingAllowListsDenyEverything()
    {
        var scope = new AgentExecutionScope("workflow", "task", "agent");
        Assert.True(scope.IsReadOnly);
        Assert.Empty(scope.AllowedToolNames);
        Assert.False(scope.AllowsTool("read_file"));
        Assert.False(scope.TryUseTool("read_file", out var refusal));
        Assert.Contains("not allowed", refusal);
        Assert.Equal(0, scope.ToolCallsUsed);
    }

    [Fact]
    public void BothParentAndChildMustExplicitlyAllowTheTool()
    {
        var scope = new AgentExecutionScope("w", "t", "a", new[] { "read_file", "search_files" },
            new[] { "read_file", "list_files" });
        Assert.True(scope.AllowsTool("read_file"));
        Assert.False(scope.AllowsTool("search_files"));
        Assert.False(scope.AllowsTool("list_files"));
        Assert.False(new AgentExecutionScope("w", "t", "a", new[] { "read_file" }).AllowsTool("read_file"));
        Assert.False(new AgentExecutionScope("w", "t", "a", parentAllowedToolNames: new[] { "read_file" }).AllowsTool("read_file"));
    }

    [Theory]
    [InlineData("write_file")]
    [InlineData("apply_patch")]
    [InlineData("run_powershell")]
    [InlineData("run_cmd")]
    [InlineData("run_git")]
    [InlineData("run_glab")]
    [InlineData("browser")]
    [InlineData("open_file")]
    [InlineData("mcp__trusted__read_file")]
    [InlineData("read_file;run_cmd")]
    [InlineData("READ_FILE")]
    [InlineData(" read_file")]
    [InlineData("read_file ")]
    [InlineData("unknown_read_tool")]
    public void HardReadOnlyCeilingCannotBeWidened(string name)
    {
        var scope = Scope(new[] { name });
        Assert.False(scope.AllowsTool(name));
        Assert.False(scope.TryUseTool(name, out _));
    }

    [Fact]
    public void SafeBuiltinsAndOptionalSkillReadersAreAvailableOnlyWhenSelected()
    {
        var names = new[] { "read_file", "list_files", "search_files", "get_current_file_path",
            "get_selected_text", "get_solution_name", "get_project_name", "load_skill", "read_skill_file" };
        var scope = Scope(names);
        Assert.All(names, name => Assert.True(scope.AllowsTool(name)));
        Assert.False(Scope(new[] { "read_file" }).AllowsTool("load_skill"));
    }

    [Fact]
    public void ConfigurationIsSnapshottedAndIdentityIsPreserved()
    {
        var child = new List<string> { "read_file" };
        var parent = new List<string> { "read_file" };
        var skills = new List<string> { "review", "review", "", "  " };
        var scope = new AgentExecutionScope("workflow", "task", "agent", child, parent,
            3, 1000, "Read only the assigned task.", skills);
        child.Clear();
        parent.Clear();
        skills.Clear();
        Assert.True(scope.AllowsTool("read_file"));
        Assert.Equal("workflow", scope.WorkflowId);
        Assert.Equal("task", scope.TaskId);
        Assert.Equal("agent", scope.AgentId);
        Assert.Equal("Read only the assigned task.", scope.Instructions);
        Assert.Equal("review", Assert.Single(scope.SkillNames));
        Assert.Equal(3, scope.MaxToolCalls);
        Assert.Equal(1000, scope.MaxContextChars);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)scope.SkillNames).Add("other"));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)scope.AllowedToolNames).Add("browser"));
    }

    [Fact]
    public void DeniedCallsDoNotSpendBudgetAndAllowedCallsDo()
    {
        var scope = Scope(new[] { "read_file" }, 1);
        Assert.False(scope.TryUseTool("browser", out _));
        Assert.True(scope.TryUseTool("read_file", out var success));
        Assert.Equal("", success);
        Assert.False(scope.TryUseTool("read_file", out var refusal));
        Assert.Contains("limit (1)", refusal);
        Assert.Equal(1, scope.ToolCallsUsed);
        Assert.True(scope.AllowsTool("read_file"));
    }

    [Fact]
    public void ZeroBudgetRefusesDispatch()
    {
        var scope = Scope(new[] { "read_file" }, 0);
        Assert.False(scope.TryUseTool("read_file", out var refusal));
        Assert.Contains("limit (0)", refusal);
        Assert.Equal(0, scope.ToolCallsUsed);
    }

    [Fact]
    public void ConcurrentReservationsCannotExceedTheBudget()
    {
        var scope = Scope(new[] { "read_file" }, 23);
        var accepted = 0;
        Parallel.For(0, 1000, _ =>
        {
            if (scope.TryUseTool("read_file", out var refusal)) Interlocked.Increment(ref accepted);
        });
        Assert.Equal(23, accepted);
        Assert.Equal(23, scope.ToolCallsUsed);
    }

    [Fact]
    public void FilterPreservesOrderRejectsMalformedDefinitionsAndCopiesSchemas()
    {
        var scope = Scope(new[] { "read_file", "search_files", "browser" });
        var read = Tool("read_file");
        var tools = new[] { Tool("browser"), Tool("search_files"), read, new ToolDefinition(),
            new ToolDefinition { Function = new JObject { ["name"] = 42 } },
            new ToolDefinition { Type = "other", Function = new JObject { ["name"] = "read_file" } } };
        var filtered = scope.FilterTools(tools);
        Assert.Equal(new[] { "search_files", "read_file" }, filtered.Select(t => (string)t.Function["name"]!));
        Assert.Equal(0, scope.ToolCallsUsed);
        read.Function["name"] = "browser";
        Assert.Equal("read_file", (string)filtered[1].Function["name"]!);
        filtered[0].Function["name"] = "changed";
        Assert.Equal("search_files", (string)tools[1].Function["name"]!);
    }

    [Fact]
    public void InvalidConfigurationFailsInsteadOfCreatingUnboundedScope()
    {
        Assert.Throws<ArgumentException>(() => new AgentExecutionScope("", "t", "a"));
        Assert.Throws<ArgumentException>(() => new AgentExecutionScope("w", " ", "a"));
        Assert.Throws<ArgumentException>(() => new AgentExecutionScope("w", "t", ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AgentExecutionScope("w", "t", "a", maxToolCalls: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AgentExecutionScope("w", "t", "a", maxContextChars: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AgentExecutionScope("w", "t", "a", maxContextChars: -1));
        Assert.Throws<ArgumentNullException>(() => Scope(new[] { "read_file" }).FilterTools(null!));
    }

    private static AgentExecutionScope Scope(string[] names, int maxToolCalls = 24) =>
        new AgentExecutionScope("w", "t", "a", names, names, maxToolCalls);

    private static ToolDefinition Tool(string name) => new ToolDefinition
    {
        Function = new JObject { ["name"] = name, ["parameters"] = new JObject { ["type"] = "object" } }
    };
}
