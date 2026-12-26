using System;
using System.IO;

namespace LiteLLM.Core;

/// <summary>File-tool confinement, not an operating-system sandbox. Shell commands must not inherit this grant.</summary>
public sealed class AgentWorkspaceBinding
{
    public AgentWorkspaceBinding(string originalRoot, string isolatedRoot)
    {
        OriginalRoot = RequiredRoot(originalRoot);
        Root = RequiredRoot(isolatedRoot);
        if (PathGuard.IsUnder(OriginalRoot, Root) || PathGuard.IsUnder(Root, OriginalRoot))
            throw new ArgumentException("A child workspace must be separate from, not inside or above, the original workspace.");
        CheckAncestors(Root);
    }

    public string OriginalRoot { get; }
    public string Root { get; }

    public string ResolveFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("An agent file path is required.");
        var pathPart = Path.IsPathRooted(path) ? path.Substring(Path.GetPathRoot(path).Length) : path;
        if (pathPart.IndexOf(':') >= 0) throw new ArgumentException("Alternate data streams are not agent project files.");
        CheckAncestors(Root);
        var full = PathGuard.Resolve(Root, path);
        var relative = full.Substring(Root.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
        // A linked worktree's .git file points at shared repository metadata. Editing it or an alternate
        // stream is not a project edit even though its lexical path is inside the worktree.
        if (relative.Length == 0 || relative.IndexOf(':') >= 0)
            throw new ArgumentException("An agent file path must name a regular workspace file.");
        foreach (var segment in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            if (string.Equals(segment.TrimEnd(' ', '.'), ".git", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Repository metadata is not an agent-editable project file.");
        return full;
    }

    private static string RequiredRoot(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value))
            throw new ArgumentException("An absolute workspace root is required.");
        var root = Path.GetFullPath(value).TrimEnd('\\', '/');
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Agent workspace does not exist: " + root);
        return root;
    }

    private static void CheckAncestors(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Agent workspace roots cannot be reached through linked directories.");
    }
}
