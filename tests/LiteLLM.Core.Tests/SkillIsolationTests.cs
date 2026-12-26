using System;
using System.IO;
using System.Linq;
using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

/// <summary>A personal skill belongs to the profile and can be reused across projects. A project skill belongs to
/// one solution: its identity includes the canonical directory and its content must never be served for another
/// project's same-named skill, nor remain cached after that project is closed for this registry.</summary>
public sealed class SkillIsolationTests
{
    [Fact]
    public void PersonalSkillCacheEntryIsReusedAcrossProjects()
    {
        using var temp = new SkillTestDirectory();
        var solutionA = Path.Combine(temp.Root, "solution-a");
        var solutionB = Path.Combine(temp.Root, "solution-b");
        temp.WriteSkill(temp.Personal, "shared", body: "PERSONAL BODY");
        temp.WriteSkill(Path.Combine(solutionA, ".agents", "skills"), "only-a", body: "A BODY");
        temp.WriteSkill(Path.Combine(solutionB, ".agents", "skills"), "only-b", body: "B BODY");
        using var registry = new SkillRegistry();

        var snapshotA = registry.Refresh(Options(temp, solutionA));
        Assert.Equal(2, registry.CacheStats.CachedSkills);
        Assert.Equal(2, registry.CacheStats.SkillMdParses);
        Assert.NotNull(snapshotA.Find("shared"));

        var snapshotB = registry.Refresh(Options(temp, solutionB));
        Assert.Equal(2, registry.CacheStats.CachedSkills); // shared reused, only-b added, only-a pruned.
        Assert.Equal(3, registry.CacheStats.SkillMdParses); // only only-b needed parsing.
        Assert.NotNull(snapshotB.Find("shared"));
        Assert.NotNull(snapshotB.Find("only-b"));
        Assert.Null(snapshotB.Find("only-a"));
        Assert.Equal("PERSONAL BODY", Body(snapshotB.Find("shared")!));
        Assert.Equal("B BODY", Body(snapshotB.Find("only-b")!));
        Assert.Equal(3, registry.CacheStats.SkillMdParses);
    }

    [Fact]
    public void SwitchingProjectsPrunesPreviousProjectEntriesAndDoesNotLeakInstructions()
    {
        using var temp = new SkillTestDirectory();
        var solutionA = Path.Combine(temp.Root, "solution-a");
        var solutionB = Path.Combine(temp.Root, "solution-b");
        temp.WriteSkill(temp.Personal, "personal", body: "PERSONAL BODY");
        temp.WriteSkill(Path.Combine(solutionA, ".agents", "skills"), "review",
            "PROJECT A DESCRIPTION", "PROJECT A BODY");
        temp.WriteSkill(Path.Combine(solutionB, ".agents", "skills"), "review",
            "PROJECT B DESCRIPTION", "PROJECT B BODY");
        using var registry = new SkillRegistry();

        var snapshotA = registry.Refresh(Options(temp, solutionA));
        Assert.Equal("PROJECT A BODY", Body(snapshotA.Find("review")!));
        var snapshotB = registry.Refresh(Options(temp, solutionB));

        Assert.Equal("PROJECT B BODY", Body(snapshotB.Find("review")!));
        Assert.Equal(2, registry.CacheStats.CachedSkills); // personal + project B only.
        Assert.Equal("PROJECT B BODY", Body(snapshotB.Find("review")!));
        // The earlier snapshot still resolves its own skill by its own directory, not project B's content.
        Assert.Equal("PROJECT A BODY", Body(snapshotA.Find("review")!));

        var plan = SkillPrompt.Build(snapshotB, null, automatic: true, toolCalling: true);
        Assert.Contains("PROJECT B DESCRIPTION", plan.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("PROJECT A DESCRIPTION", plan.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("PROJECT A BODY", plan.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("PROJECT B BODY", plan.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void IdenticallyNamedProjectSkillsDoNotShareCachedContent()
    {
        using var temp = new SkillTestDirectory();
        var solutionA = Path.Combine(temp.Root, "solution-a");
        var solutionB = Path.Combine(temp.Root, "solution-b");
        var folderA = temp.WriteSkill(Path.Combine(solutionA, ".agents", "skills"), "tests", "A tests.", "A TESTS BODY");
        var folderB = temp.WriteSkill(Path.Combine(solutionB, ".agents", "skills"), "tests", "B tests.", "B TESTS BODY");
        using var registry = new SkillRegistry();

        var snapshotA = registry.Refresh(Options(temp, solutionA));
        Assert.Equal("A TESTS BODY", Body(snapshotA.Find("tests")!));
        var snapshotB = registry.Refresh(Options(temp, solutionB));
        Assert.Equal("B TESTS BODY", Body(snapshotB.Find("tests")!));

        Assert.Equal(SkillRegistry.PathKey(folderA),
            Assert.Single(snapshotA.Effective).Directory);
        Assert.Equal(SkillRegistry.PathKey(folderB),
            Assert.Single(snapshotB.Effective).Directory);
        Assert.Equal(1, registry.CacheStats.CachedSkills); // project A's entry was pruned when B was scanned.
        // Both snapshots remain readable independently after switching; the cache key includes the canonical path.
        Assert.Equal("A TESTS BODY", Body(snapshotA.Find("tests")!));
        Assert.Equal("B TESTS BODY", Body(snapshotB.Find("tests")!));
        Assert.Equal("A TESTS BODY", Body(snapshotA.Find("tests")!));
        Assert.Equal("B TESTS BODY", Body(snapshotB.Find("tests")!));
    }

    [Fact]
    public void ClosingAProjectRemovesItsProjectEntriesButKeepsPersonalSkills()
    {
        using var temp = new SkillTestDirectory();
        var solution = Path.Combine(temp.Root, "solution");
        temp.WriteSkill(temp.Personal, "personal", body: "PERSONAL BODY");
        temp.WriteSkill(Path.Combine(solution, ".agents", "skills"), "project", body: "PROJECT BODY");
        using var registry = new SkillRegistry();

        var withSolution = registry.Refresh(Options(temp, solution));
        Assert.Equal(2, registry.CacheStats.CachedSkills);
        Assert.Equal("PROJECT BODY", Body(withSolution.Find("project")!));

        var closed = registry.Refresh(Options(temp, solutionRoot: null));
        Assert.Equal(1, registry.CacheStats.CachedSkills);
        Assert.Equal(2, registry.CacheStats.SkillMdParses);
        Assert.Equal("personal", Assert.Single(closed.Effective).Name);
        Assert.Null(closed.Find("project"));
        Assert.Equal("PERSONAL BODY", Body(closed.Find("personal")!));
    }

    [Fact]
    public void DeletingAProjectSkillFolderRemovesItsEntry()
    {
        using var temp = new SkillTestDirectory();
        var solution = Path.Combine(temp.Root, "solution");
        temp.WriteSkill(temp.Personal, "personal");
        var folder = temp.WriteSkill(Path.Combine(solution, ".agents", "skills"), "project");
        using var registry = new SkillRegistry();
        var options = Options(temp, solution);

        registry.Refresh(options);
        Assert.Equal(2, registry.CacheStats.CachedSkills);

        Directory.Delete(folder, true);
        var snapshot = registry.Refresh(options);

        Assert.Equal(1, registry.CacheStats.CachedSkills);
        Assert.Equal("personal", Assert.Single(snapshot.Effective).Name);
    }

    private static SkillDiscoveryOptions Options(SkillTestDirectory temp, string? solutionRoot) => new SkillDiscoveryOptions
    {
        SolutionRoot = solutionRoot,
        PersonalDirectory = temp.Personal,
        ProjectDirectory = SkillLocations.DefaultProjectDirectory,
        IncludeCompatibleLocations = false
    };

    private static string Body(SkillInfo skill)
    {
        Assert.True(SkillContent.TryReadBody(skill, out var body, out _, out var error), error);
        return body;
    }
}
