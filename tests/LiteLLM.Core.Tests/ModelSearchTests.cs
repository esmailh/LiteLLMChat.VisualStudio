using System;
using System.Collections.Generic;
using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class ModelSearchTests
{
    private static readonly ModelInfo Glm = new ModelInfo
    {
        Id = "z-ai/glm-5.3-flash", ServerId = Guid.NewGuid(), ServerName = "Glm"
    };
    private static readonly ModelInfo ArminGlm = new ModelInfo
    {
        Id = "z-ai/glm-5.3-flash", ServerId = Guid.NewGuid(), ServerName = "ArminGlm"
    };
    private static readonly ModelInfo Gpt = new ModelInfo
    {
        Id = "openai/gpt-4o", ServerId = Guid.NewGuid(), ServerName = "Other"
    };
    private static readonly IReadOnlyList<ModelInfo> Models = new List<ModelInfo> { Glm, ArminGlm, Gpt };

    [Fact]
    public void Filter_EmptyQueryKeepsEveryModel()
    {
        Assert.Same(Models, ModelSearch.Filter(Models, ""));
        Assert.Same(Models, ModelSearch.Filter(Models, "   "));
        Assert.Same(Models, ModelSearch.Filter(Models, null));
    }

    [Fact]
    public void Filter_MatchesConnectionNameToTellDuplicateModelsApart()
    {
        var matches = ModelSearch.Filter(Models, "armin");
        Assert.Single(matches);
        Assert.Same(ArminGlm, matches[0]);
    }

    [Fact]
    public void Filter_MatchesEveryTermAgainstModelAndConnection()
    {
        var matches = ModelSearch.Filter(Models, "GLM armin");
        Assert.Single(matches);
        Assert.Same(ArminGlm, matches[0]);
    }

    [Fact]
    public void Filter_MatchesModelIdAndDisplayName()
    {
        Assert.Same(Gpt, Assert.Single(ModelSearch.Filter(Models, "gpt-4o")));
        var named = new ModelInfo { Id = "internal", DisplayName = "Fast Reasoner", ServerName = "Gateway" };
        Assert.True(ModelSearch.Matches(named, "fast reasoner"));
        Assert.True(ModelSearch.Matches(named, "gateway"));
        Assert.False(ModelSearch.Matches(named, "missing"));
        Assert.False(ModelSearch.Matches(null, "gpt"));
    }
}
