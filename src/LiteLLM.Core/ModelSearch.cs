using System;
using System.Collections.Generic;
using System.Linq;

namespace LiteLLM.Core;

/// <summary>Filters the model picker by model name and connection. Matching is case-insensitive and every
/// whitespace-separated term must appear in the model's identity, label, API id or connection name, so a
/// query like "glm armin" keeps the models of that connection only.</summary>
public static class ModelSearch
{
    public static bool Matches(ModelInfo? model, string? query)
    {
        if (model == null) return false;
        var terms = (query ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return true;
        var haystack = string.Join("\n", new[] { model.Id, model.ApiModelId, model.DisplayName, model.Label, model.ServerName });
        foreach (var term in terms)
            if (haystack.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) return false;
        return true;
    }

    public static IReadOnlyList<ModelInfo> Filter(IReadOnlyList<ModelInfo> models, string? query)
    {
        if (models == null) return Array.Empty<ModelInfo>();
        if (string.IsNullOrWhiteSpace(query)) return models;
        return models.Where(model => Matches(model, query)).ToList();
    }
}
