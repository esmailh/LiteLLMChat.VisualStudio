using System;
using System.IO;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class AgentWorkspaceBindingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "agent-binding-" + Guid.NewGuid().ToString("N"));
    private readonly string _original;
    private readonly string _child;
    public AgentWorkspaceBindingTests()
    {
        _original = Path.Combine(_folder, "original");
        _child = Path.Combine(_folder, "child");
        Directory.CreateDirectory(_original);
        Directory.CreateDirectory(_child);
    }

    [Theory]
    [InlineData("../original/file.cs")]
    [InlineData(".git")]
    [InlineData(".git/config")]
    [InlineData("src/.git/config")]
    [InlineData("file.cs:stream")]
    [InlineData(".")]
    public void RejectsEscapesAndMetadata(string path) =>
        Assert.Throws<ArgumentException>(() => new AgentWorkspaceBinding(_original, _child).ResolveFile(path));

    [Fact]
    public void RelativeFilesResolveOnlyInsideChild() => Assert.Equal(Path.Combine(_child, "file.cs"),
        new AgentWorkspaceBinding(_original, _child).ResolveFile("file.cs"));

    [Fact]
    public void OriginalAbsolutePathIsDenied() => Assert.Throws<ArgumentException>(() =>
        new AgentWorkspaceBinding(_original, _child).ResolveFile(Path.Combine(_original, "file.cs")));

    [Fact]
    public void OverlappingRootsAreDenied()
    {
        Assert.Throws<ArgumentException>(() => new AgentWorkspaceBinding(_original, _original));
        Assert.Throws<ArgumentException>(() => new AgentWorkspaceBinding(_folder, _child));
        Assert.Throws<ArgumentException>(() => new AgentWorkspaceBinding(_child, _folder));
    }

    [Fact]
    public void WritableGrantDoesNotAuthorizeShellOrMcp()
    {
        var names = new[] { "apply_patch", "run_cmd", "run_powershell", "browser", "mcp__test__write", "run_git" };
        var scope = new AgentExecutionScope("wf", "task", "agent", names, names,
            writableWorkspace: new AgentWorkspaceBinding(_original, _child));
        Assert.False(scope.IsReadOnly);
        Assert.True(scope.AllowsTool("apply_patch"));
        foreach (var name in names) if (name != "apply_patch") Assert.False(scope.AllowsTool(name));
    }

    [Fact]
    public void WritableGrantStillRequiresParentPermission()
    {
        var scope = new AgentExecutionScope("wf", "task", "agent", new[] { "apply_patch" }, Array.Empty<string>(),
            writableWorkspace: new AgentWorkspaceBinding(_original, _child));
        Assert.False(scope.AllowsTool("apply_patch"));
    }

    public void Dispose() => Directory.Delete(_folder, true);
}
