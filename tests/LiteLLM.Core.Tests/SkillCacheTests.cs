using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

/// <summary>Caching sits inside the existing <see cref="SkillRegistry"/>: one lock, per-skill entries keyed by scope
/// and canonical paths, metadata validation at read time, and bounded resources. These tests read the public
/// cache statistics rather than private fields so they describe observable reuse and invalidation.</summary>
public sealed class SkillCacheTests
{
    [Fact]
    public void Refresh_PopulatesTheCacheAndRepeatedRefreshReusesTheSnapshot()
    {
        using var temp = new SkillTestDirectory();
        temp.WriteSkill(temp.Personal, "alpha", body: "CACHED BODY");
        using var registry = new SkillRegistry();
        var options = temp.Options();

        var first = registry.Refresh(options);
        var firstStats = registry.CacheStats;

        Assert.Equal(1, firstStats.CachedSkills);
        Assert.Equal(1, firstStats.SkillMdParses);

        var second = registry.Refresh(options);
        var skill = second.Find("alpha");
        Assert.NotNull(skill);
        Assert.True(SkillContent.TryReadBody(skill!, out var body, out _, out var error));
        Assert.Equal("", error);
        Assert.Equal("CACHED BODY", body);

        Assert.Same(first, second);
        Assert.Equal(1, registry.CacheStats.SkillMdParses);
        Assert.Equal(1, registry.CacheStats.CachedSkills);
    }

    [Fact]
    public void Refresh_UnchangedSkillOnAnotherRootDoesNotParseItAgain()
    {
        using var temp = new SkillTestDirectory();
        temp.WriteSkill(temp.Personal, "shared", body: "PERSONAL BODY");
        temp.WriteSkill(temp.Project, "project-only", body: "PROJECT BODY");
        using var registry = new SkillRegistry();
        var options = temp.Options();

        registry.Refresh(options);
        Assert.Equal(2, registry.CacheStats.SkillMdParses);

        var second = registry.Refresh(options);
        Assert.Equal("PERSONAL BODY", Body(second.Find("shared")!));
        Assert.Equal("PROJECT BODY", Body(second.Find("project-only")!));
        // Both definitions were already parsed; reading their bodies must use those cached parse results.
        Assert.Equal(2, registry.CacheStats.SkillMdParses);
    }

    [Fact]
    public void Refresh_SkillMdModificationReparsesOnlyTheChangedEntry()
    {
        using var temp = new SkillTestDirectory();
        var alphaFolder = temp.WriteSkill(temp.Personal, "alpha", body: "OLD ALPHA BODY");
        var betaFolder = temp.WriteSkill(temp.Personal, "beta", body: "BETA BODY");
        Directory.CreateDirectory(Path.Combine(alphaFolder, "references"));
        Directory.CreateDirectory(Path.Combine(betaFolder, "references"));
        File.WriteAllText(Path.Combine(alphaFolder, "references", "a.txt"), "ALPHA RESOURCE");
        File.WriteAllText(Path.Combine(betaFolder, "references", "b.txt"), "BETA RESOURCE");
        using var registry = new SkillRegistry();
        var options = temp.Options();

        var first = registry.Refresh(options);
        Assert.Equal(2, registry.CacheStats.SkillMdParses);
        Assert.True(SkillContent.TryReadResource(first.Find("alpha")!, "references/a.txt", out _, out _, out _));
        Assert.True(SkillContent.TryReadResource(first.Find("beta")!, "references/b.txt", out _, out _, out _));
        Assert.Equal(2, registry.CacheStats.ResourceReads);

        File.WriteAllText(Path.Combine(alphaFolder, "SKILL.md"),
            SkillFrontmatter.Build("alpha", "A changed description that is longer than before.", "NEW ALPHA BODY"));
        var second = registry.Refresh(options);

        Assert.NotSame(first, second);
        Assert.Equal(3, registry.CacheStats.SkillMdParses); // alpha only; beta was reused.
        Assert.Equal("A changed description that is longer than before.", second.Find("alpha")!.Description);
        Assert.Equal("NEW ALPHA BODY", Body(second.Find("alpha")!));
        Assert.Equal("BETA BODY", Body(second.Find("beta")!));
        Assert.True(SkillContent.TryReadResource(second.Find("beta")!, "references/b.txt", out var betaContent, out _, out _));
        Assert.Equal("BETA RESOURCE", betaContent);
        Assert.Equal(2, registry.CacheStats.ResourceReads); // beta's cached content survived the partial refresh.
    }

    [Fact]
    public void Refresh_DetectsResourceModificationAdditionAndDeletion()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha");
        var references = Path.Combine(folder, "references");
        Directory.CreateDirectory(references);
        var firstResource = Path.Combine(references, "a.txt");
        File.WriteAllText(firstResource, "ONE");
        using var registry = new SkillRegistry();
        var options = temp.Options();

        var first = registry.Refresh(options);
        Assert.True(SkillContent.TryReadResource(first.Find("alpha")!, "references/a.txt", out var one, out _, out _));
        Assert.Equal("ONE", one);
        Assert.Equal(1, registry.CacheStats.ResourceReads);

        File.WriteAllText(firstResource, "TWO LONGER CONTENT");
        var modified = registry.Refresh(options);
        Assert.NotSame(first, modified);
        Assert.True(SkillContent.TryReadResource(modified.Find("alpha")!, "references/a.txt", out var two, out _, out _));
        Assert.Equal("TWO LONGER CONTENT", two);
        Assert.Equal(2, registry.CacheStats.ResourceReads);

        var secondResource = Path.Combine(references, "b.txt");
        File.WriteAllText(secondResource, "ADDED RESOURCE");
        var added = registry.Refresh(options);
        Assert.NotSame(modified, added);
        Assert.Equal(2, added.Find("alpha")!.Resources.Count);
        Assert.True(SkillContent.TryReadResource(added.Find("alpha")!, "references/b.txt", out var addedContent, out _, out _));
        Assert.Equal("ADDED RESOURCE", addedContent);

        File.Delete(firstResource);
        var deleted = registry.Refresh(options);
        Assert.NotSame(added, deleted);
        var resource = Assert.Single(deleted.Find("alpha")!.Resources);
        Assert.Equal("references/b.txt", resource.RelativePath);
        Assert.Equal(3, registry.CacheStats.ResourceReads); // added resource was read once; deletion did not re-read.
    }

    [Fact]
    public void SkillContent_ReadsAnEditedResourceWithoutWaitingForRefresh()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha");
        Directory.CreateDirectory(Path.Combine(folder, "references"));
        var resource = Path.Combine(folder, "references", "notes.md");
        File.WriteAllText(resource, "OLD");
        using var registry = new SkillRegistry();
        var snapshot = registry.Refresh(temp.Options());
        var skill = snapshot.Find("alpha")!;

        Assert.True(SkillContent.TryReadResource(skill, "references/notes.md", out var oldContent, out _, out _));
        Assert.Equal("OLD", oldContent);
        Assert.Equal(1, registry.CacheStats.ResourceReads);

        File.WriteAllText(resource, "EDITED CONTENT");
        Assert.True(SkillContent.TryReadResource(skill, "references/notes.md", out var newContent, out _, out _));
        Assert.Equal("EDITED CONTENT", newContent);
        Assert.Equal(2, registry.CacheStats.ResourceReads);
    }

    [Fact]
    public void Refresh_RemovesTheEntryWhenASkillFolderIsDeleted()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha");
        using var registry = new SkillRegistry();
        var options = temp.Options();

        var first = registry.Refresh(options);
        Assert.Equal("alpha", Assert.Single(first.Effective).Name);

        Directory.Delete(folder, true);
        var second = registry.Refresh(options);

        Assert.Empty(second.Effective);
        Assert.Empty(second.All);
        Assert.Equal(0, registry.CacheStats.CachedSkills);
    }

    [Fact]
    public void Refresh_TogglingDisabledStateChangesTheSnapshotButReusesTheParsedEntry()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha");
        using var registry = new SkillRegistry();
        var options = temp.Options();

        var enabled = registry.Refresh(options);
        Assert.NotNull(enabled.Find("alpha"));
        Assert.Equal(1, registry.CacheStats.SkillMdParses);

        options.DisabledPaths = new[] { folder };
        var disabled = registry.Refresh(options);
        Assert.NotSame(enabled, disabled);
        Assert.Null(disabled.Find("alpha"));
        Assert.False(disabled.All.Single().Enabled);
        Assert.Equal(1, registry.CacheStats.SkillMdParses);

        options.DisabledPaths = Array.Empty<string>();
        var reenabled = registry.Refresh(options);
        Assert.NotNull(reenabled.Find("alpha"));
        Assert.Equal(1, registry.CacheStats.SkillMdParses);
    }

    [Fact]
    public void Refresh_DoesNotDependOnFileSystemWatcherNotifications()
    {
        // Nothing in the implementation subscribes to a watcher, so this edit is noticed only through metadata
        // validation on the next scan, exactly as a lost watcher event would require.
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha", body: "BEFORE");
        using var registry = new SkillRegistry();
        var options = temp.Options();
        var first = registry.Refresh(options);

        File.WriteAllText(Path.Combine(folder, "SKILL.md"),
            SkillFrontmatter.Build("alpha", "Changed description for the watcher-free test.", "AFTER"));
        var second = registry.Refresh(options);

        Assert.NotSame(first, second);
        Assert.Equal("AFTER", Body(second.Find("alpha")!));
    }

    [Fact]
    public void ConcurrentRefreshAndReadsProduceOneConsistentEntry()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha", body: "CONCURRENT BODY");
        Directory.CreateDirectory(Path.Combine(folder, "references"));
        File.WriteAllText(Path.Combine(folder, "references", "notes.md"), "CONCURRENT RESOURCE");
        using var registry = new SkillRegistry();
        var options = temp.Options();
        var bodies = new string[16];
        var resources = new string[16];

        Parallel.For(0, 16, index =>
        {
            var snapshot = registry.Refresh(options);
            var skill = snapshot.Find("alpha");
            Assert.NotNull(skill);
            Assert.True(SkillContent.TryReadBody(skill!, out bodies[index], out _, out var bodyError));
            Assert.Equal("", bodyError);
            Assert.True(SkillContent.TryReadResource(skill!, "references/notes.md", out resources[index], out _, out var resourceError));
            Assert.Equal("", resourceError);
        });

        for (var index = 0; index < 16; index++)
        {
            Assert.Equal("CONCURRENT BODY", bodies[index]);
            Assert.Equal("CONCURRENT RESOURCE", resources[index]);
        }
        Assert.Equal(1, registry.CacheStats.CachedSkills);
        Assert.Equal(1, registry.CacheStats.SkillMdParses);
        Assert.Equal(1, registry.CacheStats.ResourceReads);
        Assert.Equal(1, registry.CacheStats.CachedResources);
    }

    [Fact]
    public void Cache_BoundsTheNumberOfCachedSkillEntries()
    {
        using var temp = new SkillTestDirectory();
        var count = SkillRegistry.MaxCachedSkills + 4;
        for (var index = 0; index < count; index++)
            temp.WriteSkill(temp.Personal, "skill-" + index.ToString("000"));
        using var registry = new SkillRegistry();

        var snapshot = registry.Refresh(temp.Options());

        Assert.Equal(count, snapshot.Effective.Count);
        Assert.True(registry.CacheStats.CachedSkills <= SkillRegistry.MaxCachedSkills);
        Assert.Equal(SkillRegistry.MaxCachedSkills, registry.CacheStats.CachedSkills);
    }

    [Fact]
    public void Cache_BoundsCachedResourceCharacters()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha");
        var references = Path.Combine(folder, "references");
        Directory.CreateDirectory(references);
        // Each read is capped at MaxResourceChars; enough capped resources must force the char budget to evict.
        var largeText = new string('x', SkillContent.MaxResourceChars);
        var enoughToExceedCharBudget = (int)(SkillRegistry.MaxCachedResourceChars / SkillContent.MaxResourceChars) + 5;
        for (var index = 0; index < enoughToExceedCharBudget; index++)
            File.WriteAllText(Path.Combine(references, "part" + index + ".txt"), largeText);
        using var registry = new SkillRegistry();
        var snapshot = registry.Refresh(temp.Options());
        var skill = snapshot.Find("alpha")!;

        for (var index = 0; index < enoughToExceedCharBudget; index++)
        {
            Assert.True(SkillContent.TryReadResource(skill, "references/part" + index + ".txt",
                out var content, out _, out var error));
            Assert.Equal("", error);
            Assert.Equal(largeText.Length, content.Length);
        }

        var stats = registry.CacheStats;
        Assert.True(stats.CachedResources < enoughToExceedCharBudget);
        Assert.True(stats.CachedResourceChars <= SkillRegistry.MaxCachedResourceChars);
        Assert.True(stats.CachedResourceChars > 0);
    }

    [Fact]
    public void Dispose_ReleasesCachedEntriesAndRefusesFurtherScans()
    {
        using var temp = new SkillTestDirectory();
        var folder = temp.WriteSkill(temp.Personal, "alpha", body: "BODY");
        Directory.CreateDirectory(Path.Combine(folder, "references"));
        File.WriteAllText(Path.Combine(folder, "references", "notes.md"), "RESOURCE");
        var registry = new SkillRegistry();
        var options = temp.Options();
        var snapshot = registry.Refresh(options);
        Assert.True(SkillContent.TryReadBody(snapshot.Find("alpha")!, out _, out _, out _));
        Assert.True(SkillContent.TryReadResource(snapshot.Find("alpha")!, "references/notes.md", out _, out _, out _));
        Assert.True(registry.CacheStats.CachedSkills > 0);
        Assert.True(registry.CacheStats.CachedResources > 0);

        registry.Dispose();
        var stats = registry.CacheStats;

        Assert.Same(SkillRegistrySnapshot.Empty, registry.Snapshot);
        Assert.Equal(0, stats.CachedSkills);
        Assert.Equal(0, stats.CachedResources);
        Assert.Equal(0, stats.CachedResourceChars);
        Assert.Equal(0, stats.SkillMdParses);
        Assert.Equal(0, stats.ResourceReads);
        Assert.Throws<ObjectDisposedException>(() => registry.Refresh(options));
        registry.Dispose(); // Idempotent.
    }

    private static string Body(SkillInfo skill)
    {
        Assert.True(SkillContent.TryReadBody(skill, out var body, out _, out var error), error);
        return body;
    }
}
