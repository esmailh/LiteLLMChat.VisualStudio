using System;

namespace LiteLLM.Core;

/// <summary>The output-token limit sent in a request.
///
/// opencode takes this limit from the selected model — <c>limit.output</c> from models.dev or LiteLLM's
/// <c>/v1/model/info</c> — instead of applying one small constant to every model, and falls back to 32 000
/// tokens for a model outside its catalog. A reasoning model's thinking counts against the same budget, so
/// a fixed 8192 could be spent before the first visible word. Zero here means automatic: the model's
/// reported output limit, falling back to <see cref="FallbackTokens"/>. A positive value is an explicit
/// override for every model, for a server that omits or misreports its limit.
///
/// Older builds wrote the 8192 default on every save. The first load after this change moves that one value
/// to automatic once; a different value, or an 8192 chosen afterwards, is kept.</summary>
public static class OutputBudget
{
    /// <summary>Use the selected model's output limit, the opencode default.</summary>
    public const int Auto = 0;

    /// <summary>The value earlier builds wrote for the old default.</summary>
    public const int LegacyDefaultTokens = 8192;

    /// <summary>opencode's output limit for a model that has no catalog metadata.</summary>
    public const int FallbackTokens = 32_000;

    /// <summary>The limit to put on the wire. A positive setting is an override; zero or a negative value
    /// takes the model's reported output limit, or the opencode fallback when the server reported none.</summary>
    public static int Resolve(int configured, ModelInfo? model)
    {
        if (configured > 0) return configured;
        var modelLimit = model?.OutputWindowTokens ?? 0;
        return modelLimit > 0 ? modelLimit : FallbackTokens;
    }

    /// <summary>A hand-edited or negative value means automatic rather than a zero-token request.</summary>
    public static int Normalize(int configured) => configured > 0 ? configured : Auto;

    /// <summary>The one-time move from the old 8192 default to automatic. Only the old default is moved:
    /// a number somebody chose is kept, and the marker makes the move happen once so an 8192 chosen later
    /// still means 8192.</summary>
    public static int Upgrade(int configured, bool alreadyUpgraded)
    {
        if (alreadyUpgraded) return Normalize(configured);
        return configured == LegacyDefaultTokens ? Auto : Normalize(configured);
    }
}
