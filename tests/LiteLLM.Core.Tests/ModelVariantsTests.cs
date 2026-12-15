using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class ModelVariantsTests
{
    // ----- Reference syntax and resolution -----

    [Fact]
    public void ModelReference_ParseAcceptsProviderModelAndOptionalVariant()
    {
        var plain = ModelReference.Parse("litellm/gpt-4o");
        Assert.Equal("litellm", plain.ProviderId);
        Assert.Equal("gpt-4o", plain.ModelId);
        Assert.Null(plain.Variant);

        var withVariant = ModelReference.Parse("litellm/openai/gpt-4o#high");
        Assert.Equal("litellm", withVariant.ProviderId);
        Assert.Equal("openai/gpt-4o", withVariant.ModelId);
        Assert.Equal("high", withVariant.Variant);

        var slashVariant = ModelReference.Parse("a/b/c#x/y");
        Assert.Equal("a", slashVariant.ProviderId);
        Assert.Equal("b/c", slashVariant.ModelId);
        Assert.Equal("x/y", slashVariant.Variant);
    }

    [Theory]
    [InlineData("")]
    [InlineData("gpt-4o")]
    [InlineData("/gpt-4o")]
    [InlineData("litellm/")]
    [InlineData("litellm/gpt#")]
    [InlineData("litellm#x/gpt")]
    [InlineData("litellm/gpt#a#b")]
    public void ModelReference_ParseRejectsInvalidReferences(string input)
    {
        var ex = Assert.Throws<FormatException>(() => ModelReference.Parse(input));
        Assert.Equal("Invalid model reference: " + input, ex.Message);
    }

    [Fact]
    public void ModelReferences_ResolveProducesOpenCodeErrorSentences()
    {
        var variants = new Dictionary<string, IReadOnlyList<string>>
        {
            ["gpt"] = new[] { "low", "high" },
            ["plain"] = Array.Empty<string>()
        };
        IReadOnlyList<string>? Lookup(string provider, string id) =>
            provider == "p" && variants.TryGetValue(id, out var found) ? found : null;

        var resolved = ModelReferences.Resolve("p/gpt#high", Lookup);
        Assert.Equal("high", resolved.Variant);

        var invalid = Assert.Throws<ModelReferenceException>(() => ModelReferences.Resolve("bad", Lookup));
        Assert.Equal("Invalid model \"bad\". Use \"providerID/modelID\" or \"providerID/modelID#variant\".", invalid.Message);

        var missing = Assert.Throws<ModelReferenceException>(() => ModelReferences.Resolve("p/nope", Lookup));
        Assert.Equal("Model \"p/nope\" is not available. Use the models tool to see what is available.", missing.Message);

        var noVariants = Assert.Throws<ModelReferenceException>(() => ModelReferences.Resolve("p/plain#high", Lookup));
        Assert.Equal("Model \"p/plain\" has no variants. Omit the variant.", noVariants.Message);

        var missingVariant = Assert.Throws<ModelReferenceException>(() => ModelReferences.Resolve("p/gpt#max", Lookup));
        Assert.Equal("Variant \"max\" is not available for \"p/gpt\". Available: low, high.", missingVariant.Message);
    }

    // ----- Selection storage -----

    [Fact]
    public void ModelSelection_ComposesAndSplitsKeysWithVariants()
    {
        var key = new Guid("11111111-1111-1111-1111-111111111111").ToString("N") + ":openai/gpt";
        Assert.Equal(key, ModelSelection.Compose(key, null));
        Assert.Equal(key, ModelSelection.Compose(key, ""));
        Assert.Equal(key, ModelSelection.Compose(key, "default"));
        Assert.Equal(key + "#high", ModelSelection.Compose(key, "high"));

        ModelSelection.Split(key + "#high", out var baseKey, out var variant);
        Assert.Equal(key, baseKey);
        Assert.Equal("high", variant);

        ModelSelection.Split(key + "#default", out baseKey, out variant);
        Assert.Equal(key, baseKey);
        Assert.Equal("", variant);

        Assert.Equal(key, ModelSelection.SplitKey(key + "#high"));
        Assert.Equal("high", ModelSelection.SplitVariant(key + "#high"));
        Assert.Equal("", ModelSelection.SplitVariant(key));
    }

    // ----- Overlay and header merge rules -----

    [Fact]
    public void MergeOverlay_RecursesRecordsReplacesArraysAndScalarsAndKeepsBaseOrder()
    {
        var baseObj = JObject.Parse("{\"a\":1,\"nested\":{\"x\":1,\"y\":2},\"list\":[1,2],\"gone\":\"base\",\"nil\":\"base\"}");
        var overlay = JObject.Parse("{\"nested\":{\"y\":3,\"z\":4},\"list\":[3],\"gone\":null,\"nil\":null,\"new\":true}");
        var merged = ModelOverlays.MergeOverlay(baseObj, overlay)!;

        Assert.Equal(1, (int)merged["a"]!);
        Assert.Equal(1, (int)merged["nested"]!["x"]!);
        Assert.Equal(3, (int)merged["nested"]!["y"]!);
        Assert.Equal(4, (int)merged["nested"]!["z"]!);
        Assert.Equal(new[] { 3 }, merged["list"]!.Values<int>().ToArray());
        Assert.Equal(JTokenType.Null, merged["gone"]!.Type);
        Assert.Equal(JTokenType.Null, merged["nil"]!.Type);
        Assert.True((bool)merged["new"]!);
        Assert.Equal(new[] { "a", "nested", "list", "gone", "nil", "new" }, merged.Properties().Select(p => p.Name).ToArray());
        // The inputs are never mutated.
        Assert.Equal(2, (int)baseObj["nested"]!["y"]!);
        Assert.Equal(JTokenType.String, baseObj["gone"]!.Type);
    }

    [Fact]
    public void MergeHeaders_IsCaseInsensitiveAndKeepsWinningCasingAtFirstPosition()
    {
        var baseHeaders = JObject.Parse("{\"X-One\":\"1\",\"x-two\":\"2\"}");
        var overlay = JObject.Parse("{\"x-one\":\"new\",\"X-Three\":\"3\"}");
        var merged = ModelOverlays.MergeHeaders(baseHeaders, overlay)!;

        Assert.Equal(new[] { "x-one", "x-two", "X-Three" }, merged.Properties().Select(p => p.Name).ToArray());
        Assert.Equal("new", (string)merged["x-one"]!);
        Assert.Equal("2", (string)merged["x-two"]!);
        Assert.Equal("3", (string)merged["X-Three"]!);
        Assert.Null(ModelOverlays.MergeHeaders(null, null));
        Assert.Equal("1", (string)ModelOverlays.MergeHeaders(null, baseHeaders)!["X-One"]!);
    }

    [Fact]
    public void ModelSettings_StripsProviderOnlyKeysWhileVariantSettingsAlsoStripsCache()
    {
        var settings = JObject.Parse("{\"reasoningEffort\":\"high\",\"timeout\":5,\"headerTimeout\":3,\"chunkTimeout\":2,\"transport\":\"x\",\"tls\":{},\"baseURL\":\"http://x\",\"apiKey\":\"secret\",\"authToken\":\"a\",\"accessToken\":\"b\",\"cache\":{\"enabled\":true},\"compaction\":{\"auto\":true}}");
        var modelSettings = ModelOverlays.ModelSettings(settings)!;
        Assert.Equal("high", (string)modelSettings["reasoningEffort"]!);
        Assert.NotNull(modelSettings["cache"]);
        Assert.NotNull(modelSettings["compaction"]);
        foreach (var key in ModelOverlays.ProviderOnlyKeys) Assert.Null(modelSettings[key]);

        var variantSettings = ModelOverlays.VariantSettings(settings)!;
        Assert.Equal("high", (string)variantSettings["reasoningEffort"]!);
        Assert.Null(variantSettings["cache"]);
        Assert.NotNull(variantSettings["compaction"]);
        foreach (var key in ModelOverlays.ProviderOnlyKeys) Assert.Null(variantSettings[key]);
    }

    // ----- Config parsing and validation -----

    [Fact]
    public void ServerModelConfig_ParsesOpenCodeProviderOverlayShape()
    {
        var json = @"{
          ""settings"": {""reasoningEffort"":""low"",""timeout"":30},
          ""headers"": {""X-Provider"":""p""},
          ""body"": {""provider"":true},
          ""models"": {
            ""gpt-4o"": {
              ""modelID"": ""actual-gpt"",
              ""name"": ""GPT 4o"",
              ""settings"": {""temperature"":0.5},
              ""headers"": {""X-Model"":""m""},
              ""body"": {""model"":true},
              ""capabilities"": {""reasoning"": {""supported"":true,""toggle"":true,""effort"":[""low"",""default"",""high""],""budget"":{""min"":100,""max"":4000}}},
              ""limit"": {""context"": 128000},
              ""disabled"": false,
              ""variants"": [
                {""id"":""high"",""settings"":{""reasoningEffort"":""high"",""cache"":{""x"":1}},""headers"":{""X-Variant"":""v""},""body"":{""variant"":true}}
              ]
            },
            ""empty"": {""variants"": []}
          }
        }";
        Assert.True(ServerModelConfig.TryParse(json, out var config, out var error), error);
        Assert.Equal("low", (string)config.Settings!["reasoningEffort"]!);
        Assert.Equal(30, (int)config.Settings["timeout"]!);
        Assert.Equal("p", (string)config.Headers!["X-Provider"]!);
        Assert.True((bool)config.Body!["provider"]!);
        Assert.Equal(2, config.Models.Count);
        var model = config.Models["gpt-4o"];
        Assert.Equal("actual-gpt", model.ModelId);
        Assert.Equal("GPT 4o", model.Name);
        Assert.Equal("m", (string)model.Headers!["X-Model"]!);
        Assert.Equal(128000, model.LimitContext);
        Assert.False(model.Disabled);
        Assert.True(model.Reasoning!.Supported);
        Assert.True(model.Reasoning.Toggle);
        Assert.Equal(new[] { "low", "default", "high" }, model.Reasoning.Effort!.ToArray());
        Assert.Equal(100, model.Reasoning.BudgetMin);
        Assert.Equal(4000, model.Reasoning.BudgetMax);
        Assert.Single(model.Variants!);
        Assert.Equal("high", model.Variants![0].Id);
        Assert.Equal("v", (string)model.Variants[0].Headers!["X-Variant"]!);
        Assert.Empty(config.Models["empty"].Variants!);
    }

    [Theory]
    [InlineData("{", "Invalid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("{\"unknown\":1}", "Unknown setting")]
    [InlineData("{\"settings\":[]}", "settings must be a JSON object")]
    [InlineData("{\"headers\":{\"X\":1}}", "must be a string")]
    [InlineData("{\"models\":{\"a\":{\"capabilities\":{\"reasoning\":{\"supported\":true,\"effort\":[1]}}}}}", "must contain only strings")]
    [InlineData("{\"models\":{\"a\":{\"capabilities\":{\"reasoning\":{\"supported\":false,\"toggle\":true}}}}}", "only allowed when supported is true")]
    [InlineData("{\"models\":{\"a\":{\"variants\":[{\"settings\":{}}]}}}", "id must be a non-empty string")]
    [InlineData("{\"models\":{\"a\":{\"variants\":[{\"id\":\"x\",\"bogus\":1}]}}}", "unknown setting")]
    [InlineData("{\"models\":{\"a\":{\"varients\":[]}}}", "unknown setting")]
    [InlineData("{\"models\":{\"a\":{\"capabilities\":{\"tools\":false}}}}", "unknown setting")]
    [InlineData("{\"models\":{\"a\":{\"limit\":{\"input\":100}}}}", "unknown setting")]
    [InlineData("{\"models\":{\"a\":{\"limit\":{\"output\":\"big\"}}}}", "must be an integer")]
    public void ServerModelConfig_TryParseRejectsInvalidShapes(string json, string expectedFragment)
    {
        Assert.False(ServerModelConfig.TryParse(json, out _, out var error));
        Assert.Contains(expectedFragment, error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ServerModelConfig_TryParseAcceptsEmptyText()
    {
        Assert.True(ServerModelConfig.TryParse(null, out var config, out var error));
        Assert.Equal("", error);
        Assert.Empty(config.Models);
    }

    // ----- Generated variants -----

    [Fact]
    public void DefaultReasoningVariants_AreLowMediumHighEffort()
    {
        var variants = ModelVariants.DefaultReasoningVariants();
        Assert.Equal(new[] { "low", "medium", "high" }, variants.Select(v => v.Id).ToArray());
        Assert.Equal("low", (string)variants[0].Settings!["reasoningEffort"]!);
        Assert.Equal("medium", (string)variants[1].Settings!["reasoningEffort"]!);
        Assert.Equal("high", (string)variants[2].Settings!["reasoningEffort"]!);
    }

    [Fact]
    public void ResolveReasoningVariants_UsesEffortAndFiltersDefaultAndDuplicates()
    {
        Assert.Empty(ModelVariants.ResolveReasoningVariants(null));
        Assert.Empty(ModelVariants.ResolveReasoningVariants(new ReasoningConfig { Supported = false }));
        Assert.Empty(ModelVariants.ResolveReasoningVariants(new ReasoningConfig { Supported = true }));
        Assert.Empty(ModelVariants.ResolveReasoningVariants(new ReasoningConfig { Supported = true, Toggle = true, BudgetMin = 1, BudgetMax = 10 }));

        var variants = ModelVariants.ResolveReasoningVariants(new ReasoningConfig
        {
            Supported = true,
            Effort = new List<string> { "default", "minimal", "high", "minimal" }
        });
        Assert.Equal(new[] { "minimal", "high" }, variants.Select(v => v.Id).ToArray());
        Assert.Equal("minimal", (string)variants[0].Settings!["reasoningEffort"]!);
        Assert.Equal("high", (string)variants[1].Settings!["reasoningEffort"]!);
    }

    // ----- Provider/model/variant layering -----

    [Fact]
    public void ApplyConfig_MergesProviderModelAndVariantOverlaysInOrder()
    {
        var server = new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway" };
        var config = ServerModelConfig.Parse(@"{
          ""settings"": {""reasoningEffort"":""provider"",""providerOnly"":1,""timeout"":30,""baseURL"":""http://ignored""},
          ""headers"": {""X-Layer"":""provider"",""X-Provider"":""p""},
          ""body"": {""nested"":{""provider"":1},""providerBody"":true},
          ""models"": {
            ""gpt-4o"": {
              ""modelID"": ""wire-gpt"",
              ""name"": ""GPT 4o"",
              ""settings"": {""reasoningEffort"":""model"",""modelOnly"":2},
              ""headers"": {""x-layer"":""model"",""X-Model"":""m""},
              ""body"": {""nested"":{""model"":2},""modelBody"":true},
              ""limit"": {""context"": 777},
              ""variants"": [
                {""id"":""high"",""settings"":{""reasoningEffort"":""variant"",""variantOnly"":3,""cache"":{""x"":1},""timeout"":9},""headers"":{""x-layer"":""variant"",""X-Variant"":""v""},""body"":{""nested"":{""variant"":3},""variantBody"":true}}
              ]
            }
          }
        }", out var parseError);
        Assert.Equal("", parseError);

        var source = new ModelInfo
        {
            Id = "gpt-4o",
            ServerId = server.Id,
            ServerName = server.Name,
            ContextWindowTokens = 1000,
            Settings = JObject.Parse("{\"reasoningEffort\":\"source\",\"sourceOnly\":4,\"timeout\":5}"),
            Headers = JObject.Parse("{\"X-Layer\":\"source\",\"X-Source\":\"s\"}"),
            Body = JObject.Parse("{\"nested\":{\"source\":4},\"sourceBody\":true}")
        };

        var models = ModelVariants.ApplyConfig(new[] { source }, server, config);
        var built = Assert.Single(models);
        Assert.Equal("gpt-4o", built.Id);
        Assert.Equal("wire-gpt", built.RequestModelId);
        Assert.Equal("GPT 4o", built.Label);
        Assert.Equal("GPT 4o", built.DisplayName);
        Assert.Equal(777, built.ContextWindowTokens);

        // Provider-only settings are stripped before they reach the model; model settings win over provider.
        Assert.Equal("model", (string)built.Settings!["reasoningEffort"]!);
        Assert.Equal(4, (int)built.Settings["sourceOnly"]!);
        Assert.Equal(2, (int)built.Settings["modelOnly"]!);
        Assert.Equal(1, (int)built.Settings["providerOnly"]!);
        Assert.Null(built.Settings["timeout"]);
        Assert.Null(built.Settings["baseURL"]);

        // Later overlays win, and the winning header's original casing is kept.
        Assert.Equal("model", (string)built.Headers!["x-layer"]!);
        Assert.Equal("p", (string)built.Headers["X-Provider"]!);
        Assert.Equal("s", (string)built.Headers["X-Source"]!);
        Assert.Equal("m", (string)built.Headers["X-Model"]!);
        Assert.Equal(1, (int)built.Body!["nested"]!["provider"]!);
        Assert.Equal(4, (int)built.Body["nested"]!["source"]!);
        Assert.Equal(2, (int)built.Body["nested"]!["model"]!);
        Assert.True((bool)built.Body["providerBody"]!);
        Assert.True((bool)built.Body["sourceBody"]!);
        Assert.True((bool)built.Body["modelBody"]!);

        Assert.Single(built.Variants);
        Assert.Equal("high", built.Variants[0].Id);

        var selected = ModelVariants.WithVariant(built, "high");
        Assert.Equal("high", selected.VariantId);
        Assert.Equal("variant", (string)selected.Settings!["reasoningEffort"]!);
        Assert.Equal(3, (int)selected.Settings["variantOnly"]!);
        Assert.Equal(2, (int)selected.Settings["modelOnly"]!);
        Assert.Null(selected.Settings["cache"]);
        Assert.Null(selected.Settings["timeout"]);
        Assert.Equal("variant", (string)selected.Headers!["x-layer"]!);
        Assert.Equal("v", (string)selected.Headers["X-Variant"]!);
        Assert.Equal(3, (int)selected.Body!["nested"]!["variant"]!);
        Assert.Equal(2, (int)selected.Body["nested"]!["model"]!);
        Assert.True((bool)selected.Body["variantBody"]!);

        // The base model is untouched by variant selection.
        Assert.Equal("model", (string)built.Settings["reasoningEffort"]!);
        Assert.Null(built.Settings["variantOnly"]);
        Assert.Equal("", built.VariantId);
    }

    [Fact]
    public void ApplyConfig_MergesConfiguredVariantIntoGeneratedVariants()
    {
        var server = new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway" };
        var config = ServerModelConfig.Parse(@"{
          ""models"": {
            ""gpt-4o"": {
              ""variants"": [
                {""id"":""high"",""settings"":{""reasoningEffort"":""max"",""extra"":true},""headers"":{""X-High"":""1""},""body"":{""high"":true}},
                {""id"":""max"",""settings"":{""reasoningEffort"":""xhigh""}}
              ]
            }
          }
        }", out var parseError);
        Assert.Equal("", parseError);

        var source = new ModelInfo
        {
            Id = "gpt-4o",
            ServerId = server.Id,
            ServerName = server.Name,
            Variants = ModelVariants.DefaultReasoningVariants()
        };
        var built = Assert.Single(ModelVariants.ApplyConfig(new[] { source }, server, config));
        Assert.Equal(new[] { "low", "medium", "high", "max" }, built.Variants.Select(v => v.Id).ToArray());
        var high = built.Variants.Single(v => v.Id == "high");
        Assert.Equal("max", (string)high.Settings!["reasoningEffort"]!);
        Assert.True((bool)high.Settings["extra"]!);
        Assert.Equal("1", (string)high.Headers!["X-High"]!);
        Assert.True((bool)high.Body!["high"]!);
        Assert.Equal("low", (string)built.Variants.Single(v => v.Id == "low").Settings!["reasoningEffort"]!);
    }

    [Fact]
    public void ApplyConfig_ReasoningConfigReplacesBaseVariantsAndVariantListStillOverlays()
    {
        var server = new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway" };
        var source = new ModelInfo
        {
            Id = "m",
            ServerId = server.Id,
            ServerName = server.Name,
            Variants = new List<ModelVariant> { new ModelVariant { Id = "old", Settings = JObject.Parse("{\"x\":1}") } }
        };

        var disabled = ServerModelConfig.Parse("{\"models\":{\"m\":{\"capabilities\":{\"reasoning\":{\"supported\":false}}}}}", out _);
        var builtDisabled = Assert.Single(ModelVariants.ApplyConfig(new[] { source }, server, disabled));
        Assert.Empty(builtDisabled.Variants);

        var effort = ServerModelConfig.Parse("{\"models\":{\"m\":{\"capabilities\":{\"reasoning\":{\"supported\":true,\"effort\":[\"default\",\"low\",\"high\"]}},\"variants\":[{\"id\":\"high\",\"settings\":{\"reasoningEffort\":\"custom\"}}]}}}", out _);
        var builtEffort = Assert.Single(ModelVariants.ApplyConfig(new[] { source }, server, effort));
        Assert.Equal(new[] { "low", "high" }, builtEffort.Variants.Select(v => v.Id).ToArray());
        Assert.Equal("low", (string)builtEffort.Variants.Single(v => v.Id == "low").Settings!["reasoningEffort"]!);
        Assert.Equal("custom", (string)builtEffort.Variants.Single(v => v.Id == "high").Settings!["reasoningEffort"]!);
    }

    [Fact]
    public void ApplyConfig_CustomModelsGenerateDefaultsUnlessVariantsOrReasoningAreConfigured()
    {
        var server = new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway" };
        var config = ServerModelConfig.Parse(@"{
          ""models"": {
            ""auto"": {},
            ""explicitEmpty"": {""variants"": []},
            ""customVariants"": {""variants"": [{""id"":""fast"",""settings"":{""speed"":1}}]},
            ""reasoned"": {""capabilities"": {""reasoning"": {""supported"":true,""effort"":[""minimal"",""high""]}}},
            ""limited"": {""limit"": {""context"": 9000, ""output"": 3000}},
            ""off"": {""disabled"": true}
          }
        }", out var parseError);
        Assert.Equal("", parseError);

        var models = ModelVariants.ApplyConfig(Array.Empty<ModelInfo>(), server, config);
        Assert.Equal(new[] { "auto", "explicitEmpty", "customVariants", "reasoned", "limited" }, models.Select(m => m.Id).ToArray());
        var auto = models.Single(m => m.Id == "auto");
        Assert.Equal(200_000, auto.ContextWindowTokens);
        Assert.Equal(32_000, auto.OutputWindowTokens);
        Assert.True(auto.SupportsTools);
        Assert.True(auto.SupportsVision);
        Assert.False(auto.SupportsPdf);
        Assert.Equal(new[] { "low", "medium", "high" }, auto.Variants.Select(v => v.Id).ToArray());
        Assert.True(models.Single(m => m.Id == "reasoned").SupportsReasoning);
        var limited = models.Single(m => m.Id == "limited");
        Assert.Equal(9000, limited.ContextWindowTokens);
        Assert.Equal(3000, limited.OutputWindowTokens);
        Assert.Empty(models.Single(m => m.Id == "explicitEmpty").Variants);
        Assert.Equal(new[] { "fast" }, models.Single(m => m.Id == "customVariants").Variants.Select(v => v.Id).ToArray());
        Assert.Equal(new[] { "minimal", "high" }, models.Single(m => m.Id == "reasoned").Variants.Select(v => v.Id).ToArray());
    }

    [Fact]
    public void ApplyConfig_DisabledModelsAreRemovedOrNotAdded()
    {
        var server = new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway" };
        var config = ServerModelConfig.Parse("{\"models\":{\"keep\":{},\"drop\":{\"disabled\":true}}}", out _);
        var discovered = new[]
        {
            new ModelInfo { Id = "keep", ServerId = server.Id, ServerName = server.Name },
            new ModelInfo { Id = "drop", ServerId = server.Id, ServerName = server.Name }
        };
        var models = ModelVariants.ApplyConfig(discovered, server, config);
        Assert.Equal(new[] { "keep" }, models.Select(m => m.Id).ToArray());
    }

    // ----- Selection and variant errors -----

    [Fact]
    public void WithVariant_DefaultAndEmptyClearTheVariantAndUnknownThrowsExactSentence()
    {
        var model = new ModelInfo
        {
            Id = "gpt",
            Variants = new List<ModelVariant> { new ModelVariant { Id = "high", Settings = JObject.Parse("{\"reasoningEffort\":\"high\"}") } }
        };
        Assert.Equal("", ModelVariants.WithVariant(model, null).VariantId);
        Assert.Equal("", ModelVariants.WithVariant(model, "default").VariantId);
        Assert.Equal("high", ModelVariants.WithVariant(model, "high").VariantId);

        var ex = Assert.Throws<ModelVariantException>(() => ModelVariants.WithVariant(model, "max"));
        Assert.Equal("Variant unavailable for litellm/gpt: max", ex.Message);
        Assert.Equal("litellm", ex.ProviderId);
        Assert.Equal("gpt", ex.ModelId);
        Assert.Equal("max", ex.Variant);

        var customProvider = Assert.Throws<ModelVariantException>(() => ModelVariants.WithVariant(model, "max", "gateway"));
        Assert.Equal("Variant unavailable for gateway/gpt: max", customProvider.Message);
    }

    [Fact]
    public void ResolveSelected_ReadsStoredKeyWithVariantAndRejectsUnknownVariant()
    {
        var id = Guid.NewGuid();
        var model = new ModelInfo
        {
            Id = "gpt",
            ServerId = id,
            ServerName = "Gateway",
            Variants = new List<ModelVariant> { new ModelVariant { Id = "high", Settings = JObject.Parse("{\"reasoningEffort\":\"high\"}") } }
        };
        var models = new[] { model };

        var selected = ModelVariants.ResolveSelected(models, model.Key + "#high");
        Assert.NotNull(selected);
        Assert.Equal("high", selected!.VariantId);
        Assert.Equal("high", (string)selected.Settings!["reasoningEffort"]!);

        var plain = ModelVariants.ResolveSelected(models, model.Key);
        Assert.Equal("", plain!.VariantId);

        var cleared = ModelVariants.ResolveSelected(models, model.Key + "#default");
        Assert.Equal("", cleared!.VariantId);

        Assert.Null(ModelVariants.ResolveSelected(models, Guid.NewGuid().ToString("N") + ":gpt"));
        var ex = Assert.Throws<ModelVariantException>(() => ModelVariants.ResolveSelected(models, model.Key + "#max"));
        Assert.Equal("Variant unavailable for litellm/gpt: max", ex.Message);
    }

    [Fact]
    public void ModelCatalog_MatchStripsVariantFromStoredKey()
    {
        var id = Guid.NewGuid();
        var catalog = new ModelCatalog();
        var model = new ModelInfo { Id = "gpt", ServerId = id, ServerName = "Gateway" };
        catalog.Put(id, new[] { model });
        Assert.Same(model, catalog.Match(model.Key + "#high"));
        Assert.Same(model, catalog.Match(model.Key));
    }

    // ----- Discovery -----

    [Fact]
    public async Task GetModelsAsync_GroupsDeploymentsAndFallsBackToInputCost()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/v1/model/info", StringComparison.Ordinal))
                return Json(@"{
                  ""data"": [
                    {
                      ""model_name"": ""gpt-4o"",
                      ""litellm_params"": {""model"": ""openai/gpt-4o""},
                      ""model_info"": {
                        ""mode"": ""chat"",
                        ""max_input_tokens"": 1000.7,
                        ""max_output_tokens"": 200.9,
                        ""supports_function_calling"": true,
                        ""supports_vision"": true,
                        ""supports_pdf_input"": true,
                        ""supports_reasoning"": true,
                        ""input_cost_per_token"": 0.0000025,
                        ""output_cost_per_token"": 0.00001,
                        ""cache_read_input_token_cost"": 0.00000025
                      }
                    },
                    {
                      ""model_name"": ""gpt-4o"",
                      ""litellm_params"": {""model"": ""openrouter/gpt-4o""},
                      ""model_info"": {
                        ""mode"": ""chat"",
                        ""max_input_tokens"": 2000,
                        ""max_output_tokens"": 400,
                        ""supports_function_calling"": false,
                        ""supports_vision"": true,
                        ""supports_pdf_input"": false,
                        ""supports_reasoning"": false,
                        ""input_cost_per_token"": 0.000001,
                        ""output_cost_per_token"": 0.000002
                      }
                    },
                    {
                      ""model_name"": ""claude-sonnet"",
                      ""litellm_params"": {""model"": ""anthropic/claude-sonnet-4""},
                      ""model_info"": {
                        ""mode"": ""responses"",
                        ""max_input_tokens"": 500,
                        ""max_output_tokens"": 100,
                        ""supports_function_calling"": true,
                        ""supports_vision"": false,
                        ""supports_pdf_input"": false,
                        ""supports_reasoning"": true,
                        ""input_cost_per_token"": 0.000003,
                        ""output_cost_per_token"": 0.000015
                      }
                    },
                    {""model_name"": ""embed"", ""model_info"": {""mode"": ""embedding""}},
                    {""model_name"": ""bad"", ""model_info"": {""mode"": ""chat"", ""max_input_tokens"": ""oops""}}
                  ]
                }");
            return Json(@"{""data"":[]}");
        });
        var protector = new ApiKeyProtector();
        var server = new ServerConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "Gateway",
            BaseUrl = "http://localhost:4000",
            Enabled = true,
            ProtectedApiKey = protector.Protect("secret"),
            ModelConfigJson = "{\"headers\":{\"X-Provider\":\"p\",\"Authorization\":\"Bearer from-config\"}}"
        };

        using (var client = new LiteLlmClient(new HttpClient(handler), protector))
        {
            var models = await client.GetModelsAsync(server, 5, CancellationToken.None);
            Assert.Equal(new[] { "gpt-4o", "claude-sonnet" }, models.Select(m => m.Id).ToArray());

            var gpt = models[0];
            Assert.Equal(1000, gpt.ContextWindowTokens);
            Assert.Equal(200, gpt.OutputWindowTokens);
            Assert.False(gpt.SupportsTools);
            Assert.True(gpt.SupportsVision);
            Assert.False(gpt.SupportsPdf);
            Assert.False(gpt.SupportsReasoning);
            Assert.False(gpt.IsClaude);
            Assert.Empty(gpt.Variants);
            Assert.Equal(2.5, gpt.InputCostPerMillion!.Value, 6);
            Assert.Equal(10, gpt.OutputCostPerMillion!.Value, 6);
            Assert.Equal(0.25, gpt.CacheReadCostPerMillion!.Value, 6);
            Assert.Equal(2.5, gpt.CacheWriteCostPerMillion!.Value, 6);

            var claude = models[1];
            Assert.Equal(500, claude.ContextWindowTokens);
            Assert.Equal(100, claude.OutputWindowTokens);
            Assert.True(claude.SupportsTools);
            Assert.False(claude.SupportsVision);
            Assert.False(claude.SupportsPdf);
            Assert.True(claude.SupportsReasoning);
            Assert.True(claude.IsClaude);
            Assert.Equal(new[] { "low", "medium", "high" }, claude.Variants.Select(v => v.Id).ToArray());
            Assert.Equal(3, claude.InputCostPerMillion!.Value, 6);
            Assert.Equal(15, claude.OutputCostPerMillion!.Value, 6);
            Assert.Equal(3, claude.CacheReadCostPerMillion!.Value, 6);
            Assert.Equal(3, claude.CacheWriteCostPerMillion!.Value, 6);
        }

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/v1/model/info", request.Path);
        Assert.Equal("p", request.Headers["X-Provider"]);
        // The stored credential's Authorization is applied after configured headers, so it wins.
        Assert.Equal("Bearer secret", request.Headers["Authorization"]);
    }

    [Fact]
    public async Task GetModelsAsync_FallsBackToModelsListWhenModelInfoIsRefused()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/v1/model/info", StringComparison.Ordinal))
                return Json("{\"error\":\"forbidden\"}", HttpStatusCode.Forbidden);
            return Json(@"{
              ""data"": [
                {""id"":""listed-model"",""mode"":""chat"",""max_input_tokens"":4096,""max_output_tokens"":512,""owned_by"":""x""},
                {""id"":""bad"",""mode"":5},
                {""id"":""image-model"",""mode"":""image""}
              ]
            }");
        });
        var server = new ServerConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "Gateway",
            BaseUrl = "http://localhost:4000",
            Enabled = true,
            ModelConfigJson = "{\"models\":{\"listed-model\":{\"variants\":[{\"id\":\"fast\",\"settings\":{\"reasoningEffort\":\"low\"}}]}}}"
        };

        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            var models = await client.GetModelsAsync(server, 5, CancellationToken.None);
            var model = Assert.Single(models);
            Assert.Equal("listed-model", model.Id);
            Assert.Equal(4096, model.ContextWindowTokens);
            Assert.Equal(512, model.OutputWindowTokens);
            Assert.False(model.SupportsTools);
            Assert.False(model.SupportsReasoning);
            Assert.Equal(new[] { "fast" }, model.Variants.Select(v => v.Id).ToArray());
        }
        Assert.Equal(new[] { "/v1/model/info", "/v1/models" }, handler.Requests.Select(r => r.Path).ToArray());
    }

    [Fact]
    public async Task GetModelsAsync_TreatsEmptyModelInfoAsAnExplicitEmptyList()
    {
        var handler = new RecordingHandler((_, _) => Json("{\"data\":[]}"));
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            var models = await client.GetModelsAsync(new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway", BaseUrl = "http://localhost:4000" }, 5, CancellationToken.None);
            Assert.Empty(models);
        }
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/v1/model/info", request.Path);
    }

    [Fact]
    public async Task GetModelsAsync_FallsBackToModelsListWhenModelInfoIsAPlainList()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/v1/model/info", StringComparison.Ordinal))
                return Json("{\"data\":[{\"id\":\"plain\"}]}");
            return Json("{\"data\":[{\"id\":\"plain\",\"mode\":\"chat\"}]}");
        });
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            var models = await client.GetModelsAsync(new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway", BaseUrl = "http://localhost:4000" }, 5, CancellationToken.None);
            Assert.Equal(new[] { "plain" }, models.Select(m => m.Id).ToArray());
        }
        Assert.Equal(new[] { "/v1/model/info", "/v1/models" }, handler.Requests.Select(r => r.Path).ToArray());
    }

    [Fact]
    public async Task GetModelsAsync_DoesNotFallBackOnTransientModelInfoFailure()
    {
        var handler = new RecordingHandler((_, _) => Json("{\"error\":\"down\"}", HttpStatusCode.InternalServerError));
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            await Assert.ThrowsAsync<LiteLlmException>(() =>
                client.GetModelsAsync(new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway", BaseUrl = "http://localhost:4000" }, 5, CancellationToken.None));
        }
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("/v1/model/info", request.Path));
    }

    [Fact]
    public async Task GetModelsAsync_RejectsInvalidVariantConfiguration()
    {
        var handler = new RecordingHandler((_, _) => Json("{\"data\":[]}"));
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            var ex = await Assert.ThrowsAsync<LiteLlmException>(() =>
                client.GetModelsAsync(new ServerConfiguration { Id = Guid.NewGuid(), Name = "Gateway", BaseUrl = "http://localhost:4000", ModelConfigJson = "{\"unknown\":1}" }, 5, CancellationToken.None));
            Assert.Contains("Unknown setting", ex.TechnicalDetails, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Empty(handler.Requests);
    }

    // ----- Request application -----

    [Fact]
    public async Task CompleteAsync_AppliesModelSettingsWithOpenAIChatRules()
    {
        var handler = new RecordingHandler((_, _) => Json("{\"choices\":[{\"message\":{\"content\":\"ok\"}}]}"));
        var model = new ModelInfo
        {
            Id = "catalog-model",
            ApiModelId = "wire-model",
            Settings = JObject.Parse(@"{
              ""reasoningEffort"": ""high"",
              ""textVerbosity"": ""low"",
              ""serviceTier"": ""flex"",
              ""safetyIdentifier"": ""user-1"",
              ""metadata"": {""a"":""b""},
              ""parallelToolCalls"": true,
              ""store"": true,
              ""reasoningSummary"": ""detailed"",
              ""include"": [""reasoning.encrypted_content""],
              ""topLogprobs"": 2,
              ""temperature"": 0.9,
              ""customUnknown"": {""k"": 1},
              ""nullUnknown"": null,
              ""cache"": {""x"": 1},
              ""compaction"": {""auto"": true},
              ""encoding"": ""gzip"",
              ""timeout"": 99,
              ""baseURL"": ""http://evil"",
              ""extraBody"": {""fromExtra"": true}
            }")
        };
        var tools = new[]
        {
            new ToolDefinition { Function = JObject.Parse("{\"name\":\"get\",\"description\":\"d\",\"parameters\":{\"type\":\"object\"}}") }
        };
        var settings = new UserSettings { EnableToolCalling = true, MaxTokens = 1024, Temperature = 0.2 };
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            var message = await client.CompleteAsync(Server(), model, new[] { new ChatMessage { Role = "user", Content = "hi" } }, settings, tools, CancellationToken.None);
            Assert.Equal("ok", message.Content);
        }

        var request = Assert.Single(handler.Requests);
        var payload = JObject.Parse(request.Body!);
        Assert.Equal("wire-model", (string)payload["model"]!);
        Assert.Equal(1024, (int)payload["max_tokens"]!);
        Assert.Equal(0.2, (double)payload["temperature"]!, 6);
        Assert.Equal("high", (string)payload["reasoning_effort"]!);
        Assert.Equal("low", (string)payload["verbosity"]!);
        Assert.Equal("flex", (string)payload["service_tier"]!);
        Assert.Equal("user-1", (string)payload["safety_identifier"]!);
        Assert.Equal("b", (string)payload["metadata"]!["a"]!);
        Assert.True((bool)payload["parallel_tool_calls"]!);
        Assert.NotNull(payload["tools"]);
        Assert.Null(payload["store"]);
        Assert.Null(payload["reasoningSummary"]);
        Assert.Null(payload["reasoning_summary"]);
        Assert.Null(payload["include"]);
        Assert.Null(payload["topLogprobs"]);
        Assert.Null(payload["top_logprobs"]);
        Assert.Null(payload["cache"]);
        Assert.Null(payload["compaction"]);
        Assert.Null(payload["encoding"]);
        Assert.Null(payload["timeout"]);
        Assert.Null(payload["baseURL"]);
        Assert.Null(payload["extraBody"]);
        Assert.Equal(1, (int)payload["customUnknown"]!["k"]!);
        Assert.Equal(JTokenType.Null, payload["nullUnknown"]!.Type);
        Assert.True((bool)payload["fromExtra"]!);
    }

    [Fact]
    public async Task CompleteAsync_AppliesBodyOverlayLastAndModelHeadersBeforeStoredCredential()
    {
        var handler = new RecordingHandler((_, _) => Json("{\"choices\":[{\"message\":{\"content\":\"ok\"}}]}"));
        var protector = new ApiKeyProtector();
        var server = new ServerConfiguration
        {
            Name = "Test",
            BaseUrl = "http://localhost:4000",
            ProtectedApiKey = protector.Protect("secret")
        };
        var model = new ModelInfo
        {
            Id = "catalog-model",
            ApiModelId = "wire-model",
            Settings = JObject.Parse("{\"extraBody\":{\"nested\":{\"x\":1},\"fromExtra\":true},\"temperature\":0.9}"),
            Headers = JObject.Parse("{\"X-Test\":\"one\",\"Authorization\":\"Bearer from-model\"}"),
            Body = JObject.Parse("{\"temperature\":0.7,\"nested\":{\"y\":2},\"fromBody\":true}")
        };
        using (var client = new LiteLlmClient(new HttpClient(handler), protector))
        {
            await client.CompleteAsync(server, model, new[] { new ChatMessage { Role = "user", Content = "hi" } }, new UserSettings { Temperature = 0.2 }, null, CancellationToken.None);
        }

        var request = Assert.Single(handler.Requests);
        var payload = JObject.Parse(request.Body!);
        Assert.Equal("wire-model", (string)payload["model"]!);
        Assert.Equal(0.7, (double)payload["temperature"]!, 6);
        Assert.Equal(1, (int)payload["nested"]!["x"]!);
        Assert.Equal(2, (int)payload["nested"]!["y"]!);
        Assert.True((bool)payload["fromExtra"]!);
        Assert.True((bool)payload["fromBody"]!);
        Assert.Null(payload["parallel_tool_calls"]);
        Assert.Equal("one", request.Headers["X-Test"]);
        Assert.Equal("Bearer secret", request.Headers["Authorization"]);
    }

    [Fact]
    public async Task CompleteAsync_DropsMalformedMetadataAndOmitsParallelToolCallsWithoutTools()
    {
        var handler = new RecordingHandler((_, _) => Json("{\"choices\":[{\"message\":{\"content\":\"ok\"}}]}"));
        var model = new ModelInfo
        {
            Id = "m",
            Settings = JObject.Parse("{\"metadata\":{\"a\":1},\"parallelToolCalls\":true}")
        };
        using (var client = new LiteLlmClient(new HttpClient(handler)))
        {
            await client.CompleteAsync(Server(), model, new[] { new ChatMessage { Role = "user", Content = "hi" } }, new UserSettings { EnableToolCalling = true }, null, CancellationToken.None);
        }
        var payload = JObject.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Null(payload["metadata"]);
        Assert.Null(payload["parallel_tool_calls"]);
    }

    // ----- Helpers -----

    private static ServerConfiguration Server() => new ServerConfiguration { Name = "Test", BaseUrl = "http://localhost:4000" };

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class RecordedRequest
    {
        public string Path { get; set; } = "";
        public string? Body { get; set; }
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string?, HttpResponseMessage> _respond;
        internal RecordingHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) => _respond = respond;
        internal List<RecordedRequest> Requests { get; } = new List<RecordedRequest>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync();
            var recorded = new RecordedRequest { Path = request.RequestUri!.AbsolutePath, Body = body };
            foreach (var header in request.Headers) recorded.Headers[header.Key] = string.Join(",", header.Value);
            if (request.Content != null)
                foreach (var header in request.Content.Headers) recorded.Headers[header.Key] = string.Join(",", header.Value);
            Requests.Add(recorded);
            return _respond(request, body);
        }
    }
}
