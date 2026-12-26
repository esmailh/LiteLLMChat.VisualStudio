using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "atomic-file-" + Guid.NewGuid().ToString("N"));
    private string Target => Path.Combine(_directory, "store.json");

    [Fact]
    public void ReplacePublishesCompleteBytesKeepsBackupAndLeavesNoTemporaryFiles()
    {
        AtomicFile.WriteAllText(Target, "first", new UTF8Encoding(false));
        AtomicFile.WriteAllText(Target, "second", new UTF8Encoding(false), Target + ".bak");
        Assert.Equal("second", File.ReadAllText(Target));
        Assert.Equal("first", File.ReadAllText(Target + ".bak"));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void FailedStagedValidationLeavesTheCommittedFileAndBackupUntouched()
    {
        AtomicFile.WriteAllText(Target, "committed", new UTF8Encoding(false), Target + ".bak");
        File.WriteAllText(Target + ".bak", "previous-backup");
        var ex = Assert.Throws<InvalidDataException>(() =>
            AtomicFile.WriteAllText(Target, "candidate", new UTF8Encoding(false), Target + ".bak",
                staged => throw new InvalidDataException("invalid staged payload")));
        Assert.Equal("invalid staged payload", ex.Message);
        Assert.Equal("committed", File.ReadAllText(Target));
        Assert.Equal("previous-backup", File.ReadAllText(Target + ".bak"));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentWritersNeverExposePartialContentOrLeftoverTemporaries()
    {
        Directory.CreateDirectory(_directory);
        var payloads = Enumerable.Range(0, 16).Select(i => new string((char)('a' + i), 24000)).ToArray();
        for (int round = 0; round < 8; round++)
        {
            await Task.WhenAll(payloads.Select(payload => Task.Run(() =>
                AtomicFile.WriteAllText(Target, payload, new UTF8Encoding(false)))));
            var observed = File.ReadAllText(Target);
            Assert.Contains(observed, payloads);
            Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        }
    }

    [Fact]
    public void SharingViolationOnCommitFailsClosedWithoutDamagingTheDestination()
    {
        Directory.CreateDirectory(_directory);
        AtomicFile.WriteAllText(Target, "safe", new UTF8Encoding(false));
        using (var locked = new FileStream(Target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => AtomicFile.WriteAllText(Target, "new", new UTF8Encoding(false)));
        }
        Assert.Equal("safe", File.ReadAllText(Target));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
        catch (Exception) { }
    }
}
