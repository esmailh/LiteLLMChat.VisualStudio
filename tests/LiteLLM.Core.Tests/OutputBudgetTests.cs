using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiteLLM.Core.Tests;

/// <summary>opencode takes the output limit from the selected model instead of a fixed 8192, and lets a
/// reasoning variant lower the effort when thinking would consume the whole budget. These tests cover the
/// automatic limit, its fallback, and the one-time move from the old default.</summary>
public sealed class OutputBudgetTests
{
    [Fact]
    public void AutomaticUsesTheModelsReportedOutputLimit()
    {
        Assert.Equal(64_000, OutputBudget.Resolve(OutputBudget.Auto, new ModelInfo { OutputWindowTokens = 64_000 }));
        Assert.Equal(32_000, OutputBudget.Resolve(OutputBudget.Auto, new ModelInfo { OutputWindowTokens = 0 }));
        Assert.Equal(32_000, OutputBudget.Resolve(OutputBudget.Auto, null));
        Assert.Equal(32_000, OutputBudget.Resolve(-5, null));
    }

    [Fact]
    public void APositiveSettingOverridesTheModelForEveryModel()
    {
        Assert.Equal(16_384, OutputBudget.Resolve(16_384, new ModelInfo { OutputWindowTokens = 64_000 }));
        Assert.Equal(16_384, OutputBudget.Resolve(16_384, null));
    }

    [Fact]
    public void UpgradeLiftsOnlyTheOldDefaultAndOnlyOnce()
    {
        Assert.Equal(OutputBudget.Auto, OutputBudget.Upgrade(OutputBudget.LegacyDefaultTokens, alreadyUpgraded: false));
        Assert.Equal(16_384, OutputBudget.Upgrade(16_384, alreadyUpgraded: false));
        Assert.Equal(OutputBudget.LegacyDefaultTokens, OutputBudget.Upgrade(OutputBudget.LegacyDefaultTokens, alreadyUpgraded: true));
        Assert.Equal(OutputBudget.Auto, OutputBudget.Upgrade(-1, alreadyUpgraded: true));
    }

    [Theory]
    [InlineData(0, 64_000, 64_000)]
    [InlineData(0, 0, 32_000)]
    [InlineData(2_048, 64_000, 2_048)]
    public async Task CompleteAsyncSendsTheResolvedOutputBudget(int configured, int modelLimit, int expected)
    {
        var handler = new RecordingHandler((_, _) => Json("{\"choices\":[{\"message\":{\"content\":\"ok\"}}]}"));
        var settings = new UserSettings { MaxTokens = configured };
        var model = new ModelInfo { Id = "m", OutputWindowTokens = modelLimit };
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            await client.CompleteAsync(Server(), model, new[] { new ChatMessage { Role = "user", Content = "hi" } },
                settings, null, CancellationToken.None);
        }
        var payload = JObject.Parse(Assert.Single(handler.Requests)!);
        Assert.Equal(expected, (int)payload["max_tokens"]!);
    }

    [Fact]
    public void AutomaticReservationNeverConsumesTheWholeSmallWindow()
    {
        var settings = new UserSettings { MaxTokens = OutputBudget.Auto };
        // Unknown model: the 32 000 fallback would exceed a 32768-token window if reserved whole, so only half
        // the window is reserved; there is still room for a prompt and the 10% headroom.
        Assert.Equal(26216, ModelRequestBudget.Limit(new ModelInfo { ContextWindowTokens = 32768 }, settings));
    }

    private static ServerConfiguration Server() => new ServerConfiguration { Name = "Test", BaseUrl = "http://localhost:4000" };

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string?, HttpResponseMessage> _respond;
        internal RecordingHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) => _respond = respond;
        internal List<string?> Requests { get; } = new List<string?>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync();
            Requests.Add(body);
            return _respond(request, body);
        }
    }
}
