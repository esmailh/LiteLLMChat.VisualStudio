using System;
using System.IO;
using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

/// <summary>The agent browser's sign-in store: exact-origin lookup, DPAPI-protected username and password on disk,
/// and a damaged file that is ignored rather than allowed to fail a page action.</summary>
public sealed class BrowserCredentialsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "litellm-browser-credentials-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
        catch (Exception) { }
    }

    private BrowserCredentialStore Store() =>
        new BrowserCredentialStore(Path.Combine(_directory, "browser-credentials.json"));

    [Fact]
    public void Save_ProtectsBothFieldsAndFindReturnsThemForTheCanonicalOrigin()
    {
        var store = Store();

        Assert.True(store.Save("HTTPS://Example.COM:443/login?next=1", "ada@example.com", "correct horse battery staple"));
        var found = Store().Find("https://example.com/other");

        Assert.NotNull(found);
        Assert.Equal("https://example.com", found!.Origin);
        Assert.Equal("ada@example.com", found.Username);
        Assert.Equal("correct horse battery staple", found.Password);

        var file = File.ReadAllText(store.FilePath);
        Assert.DoesNotContain("ada@example.com", file, StringComparison.Ordinal);
        Assert.DoesNotContain("correct horse battery staple", file, StringComparison.Ordinal);
        Assert.Contains("https://example.com", file, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_ReplacesTheEarlierSignInForTheSameOrigin()
    {
        var store = Store();
        store.Save("https://example.com/login", "old-user", "old-password");
        store.Save("https://example.com/other", "new-user", "new-password");

        var found = store.Find("https://example.com");

        Assert.NotNull(found);
        Assert.Equal("new-user", found!.Username);
        Assert.Equal("new-password", found.Password);
    }

    [Fact]
    public void Find_NeverReturnsOneOriginsSignInToAnotherOrigin()
    {
        var store = Store();
        store.Save("https://example.com", "example-user", "example-password");

        Assert.Null(store.Find("https://other.example"));
        Assert.Null(store.Find("http://example.com"));
        Assert.Null(store.Find("https://example.com:8443"));
    }

    [Fact]
    public void Save_WithAnEmptyUsernameKeepsTheStoredUsernameForAReauthenticationForm()
    {
        var store = Store();
        store.Save("https://example.com", "ada", "first-password");

        Assert.True(store.Save("https://example.com", "", "second-password"));
        var found = store.Find("https://example.com");

        Assert.NotNull(found);
        Assert.Equal("ada", found!.Username);
        Assert.Equal("second-password", found.Password);
    }

    [Fact]
    public void Save_NeedsAPasswordAndAUsernameWhenNoEntryExistsYet()
    {
        var store = Store();

        Assert.False(store.Save("https://example.com", "ada", ""));
        Assert.False(store.Save("https://example.com", "", "secret"));
        Assert.Null(store.Find("https://example.com"));
    }

    [Theory]
    [InlineData("file:///C:/secret.html")]
    [InlineData("javascript:alert(1)")]
    [InlineData("example.com")]
    [InlineData("")]
    public void Save_RefusesAnythingThatIsNotAnHttpOrigin(string address)
    {
        Assert.False(Store().Save(address, "ada", "secret"));
    }

    [Fact]
    public void Load_IgnoresADamagedFileInsteadOfThrowing()
    {
        Directory.CreateDirectory(_directory);
        var store = Store();
        File.WriteAllText(store.FilePath, "{not valid json");

        Assert.Null(store.Find("https://example.com"));
        Assert.True(store.Save("https://example.com", "ada", "secret"));
        Assert.Equal("ada", store.Find("https://example.com")!.Username);
    }

    [Theory]
    [InlineData("https://Example.com/login?x=1", "https://example.com")]
    [InlineData("http://example.com:8080/a", "http://example.com:8080")]
    [InlineData("https://example.com:443/", "https://example.com")]
    [InlineData("https://example.com", "https://example.com")]
    public void TryOrigin_ReturnsSchemeHostAndNonDefaultPort(string address, string expected)
    {
        Assert.True(BrowserCredentialStore.TryOrigin(address, out var origin));
        Assert.Equal(expected, origin);
    }

    [Fact]
    public void Paths_KeepTheStoreBesideTheProfile()
    {
        Assert.Equal(
            Path.Combine(@"C:\Users\ada\AppData\Local", "LiteLLM.VisualStudio", "browser-credentials.json"),
            BrowserCredentialStore.DefaultPath(@"C:\Users\ada\AppData\Local"));
        Assert.Equal(
            Path.Combine(@"C:\Users\ada\AppData\Local\LiteLLM.VisualStudio", "browser-credentials.json"),
            BrowserCredentialStore.PathForProfile(@"C:\Users\ada\AppData\Local\LiteLLM.VisualStudio\browser"));
    }
}
