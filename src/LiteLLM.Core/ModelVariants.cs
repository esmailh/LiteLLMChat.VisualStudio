using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

/// <summary>One named option for a model. Its settings, headers and body are applied after the
/// provider's and the model's own values.</summary>
public sealed class ModelVariant
{
    public string Id { get; set; } = "";
    public JObject? Settings { get; set; }
    public JObject? Headers { get; set; }
    public JObject? Body { get; set; }
}

/// <summary>models.dev v2's <c>capabilities.reasoning</c> shape. <c>Effort == null</c> means the
/// effort control was not configured, which is different from an empty effort array.</summary>
public sealed class ReasoningConfig
{
    public bool Supported { get; set; }
    public bool Toggle { get; set; }
    public List<string>? Effort { get; set; }
    public long? BudgetMin { get; set; }
    public long? BudgetMax { get; set; }
}

/// <summary>One model entry inside a server's variant configuration.</summary>
public sealed class ModelConfig
{
    public string? ModelId { get; set; }
    public string? Name { get; set; }
    public JObject? Settings { get; set; }
    public JObject? Headers { get; set; }
    public JObject? Body { get; set; }
    public ReasoningConfig? Reasoning { get; set; }
    /// <summary>Null means the property was absent. An empty array was explicitly configured and
    /// suppresses the default generated variants.</summary>
    public List<ModelVariant>? Variants { get; set; }
    public int? LimitContext { get; set; }
    public int? LimitOutput { get; set; }
    public bool? Disabled { get; set; }
}

/// <summary>The OpenCode provider entry shape accepted in a server's configuration box. Server
/// identity and URL stay on <see cref="ServerConfiguration"/>; this carries settings, headers,
/// body and per-model overlays.</summary>
public sealed class ServerModelConfig
{
    public JObject? Settings { get; set; }
    public JObject? Headers { get; set; }
    public JObject? Body { get; set; }
    public Dictionary<string, ModelConfig> Models { get; set; } = new Dictionary<string, ModelConfig>(StringComparer.Ordinal);

    public static ServerModelConfig Parse(string? json, out string error)
    {
        if (!TryParse(json, out var config, out error)) return new ServerModelConfig();
        return config;
    }

    public static bool TryParse(string? json, out ServerModelConfig config, out string error)
    {
        config = new ServerModelConfig();
        error = "";
        if (string.IsNullOrWhiteSpace(json)) return true;
        JToken root;
        try
        {
            root = JToken.Parse(json!, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
        }
        catch (JsonException ex)
        {
            error = "Invalid JSON: " + ex.Message;
            return false;
        }
        if (!(root is JObject obj))
        {
            error = "The configuration must be a JSON object.";
            return false;
        }
        foreach (var property in obj.Properties())
        {
            if (property.Name != "settings" && property.Name != "headers" && property.Name != "body" && property.Name != "models")
            {
                error = "Unknown setting \"" + property.Name + "\". Use settings, headers, body or models.";
                return false;
            }
        }
        if (obj.Property("settings") != null)
        {
            if (!TryReadObject(obj["settings"]!, "settings", out var settings, out error)) return false;
            config.Settings = settings;
        }
        if (obj.Property("headers") != null)
        {
            if (!TryReadHeaders(obj["headers"]!, "headers", out var headers, out error)) return false;
            config.Headers = headers;
        }
        if (obj.Property("body") != null)
        {
            if (!TryReadObject(obj["body"]!, "body", out var body, out error)) return false;
            config.Body = body;
        }
        if (obj.Property("models") != null)
        {
            if (!(obj["models"] is JObject models))
            {
                error = "models must be a JSON object keyed by model id.";
                return false;
            }
            foreach (var modelProperty in models.Properties())
            {
                if (string.IsNullOrEmpty(modelProperty.Name))
                {
                    error = "A model id in models cannot be empty.";
                    return false;
                }
                if (!TryReadModel(modelProperty.Value, "models." + modelProperty.Name, out var model, out error)) return false;
                config.Models[modelProperty.Name] = model;
            }
        }
        return true;
    }

    private static bool TryReadModel(JToken token, string path, out ModelConfig model, out string error)
    {
        model = new ModelConfig();
        error = "";
        if (!(token is JObject obj))
        {
            error = path + " must be a JSON object.";
            return false;
        }
        foreach (var property in obj.Properties())
        {
            if (property.Name == "modelID" || property.Name == "name" || property.Name == "settings" ||
                property.Name == "headers" || property.Name == "body" || property.Name == "capabilities" ||
                property.Name == "limit" || property.Name == "disabled" || property.Name == "variants")
                continue;
            error = path + " has an unknown setting \"" + property.Name + "\". Use modelID, name, settings, headers, body, capabilities, limit, disabled or variants.";
            return false;
        }
        if (obj.Property("modelID") != null)
        {
            if (!(obj["modelID"] is JValue ml) || ml.Type != JTokenType.String || string.IsNullOrEmpty((string?)ml))
            {
                error = path + ".modelID must be a non-empty string.";
                return false;
            }
            model.ModelId = (string)ml!;
        }
        if (obj.Property("name") != null)
        {
            if (!(obj["name"] is JValue name) || name.Type != JTokenType.String)
            {
                error = path + ".name must be a string.";
                return false;
            }
            model.Name = (string)name!;
        }
        if (obj.Property("settings") != null)
        {
            if (!TryReadObject(obj["settings"]!, path + ".settings", out var settings, out error)) return false;
            model.Settings = settings;
        }
        if (obj.Property("headers") != null)
        {
            if (!TryReadHeaders(obj["headers"]!, path + ".headers", out var headers, out error)) return false;
            model.Headers = headers;
        }
        if (obj.Property("body") != null)
        {
            if (!TryReadObject(obj["body"]!, path + ".body", out var body, out error)) return false;
            model.Body = body;
        }
        if (obj.Property("capabilities") != null)
        {
            if (!(obj["capabilities"] is JObject capabilities))
            {
                error = path + ".capabilities must be a JSON object.";
                return false;
            }
            foreach (var property in capabilities.Properties())
            {
                if (property.Name == "reasoning") continue;
                error = path + ".capabilities has an unknown setting \"" + property.Name + "\". Only reasoning is supported here.";
                return false;
            }
            if (capabilities.Property("reasoning") != null)
            {
                if (!TryReadReasoning(capabilities["reasoning"]!, path + ".capabilities.reasoning", out var reasoning, out error)) return false;
                model.Reasoning = reasoning;
            }
        }
        if (obj.Property("limit") != null)
        {
            if (!(obj["limit"] is JObject limit))
            {
                error = path + ".limit must be a JSON object.";
                return false;
            }
            foreach (var property in limit.Properties())
            {
                if (property.Name != "context" && property.Name != "output")
                {
                    error = path + ".limit has an unknown setting \"" + property.Name + "\". Use context or output.";
                    return false;
                }
                if (!(property.Value is JValue number) || number.Type != JTokenType.Integer)
                {
                    error = path + ".limit." + property.Name + " must be an integer.";
                    return false;
                }
                var value = number.Value<long>();
                if (value < 0 || value > int.MaxValue)
                {
                    error = path + ".limit." + property.Name + " is outside the supported range.";
                    return false;
                }
                if (property.Name == "context") model.LimitContext = (int)value; else model.LimitOutput = (int)value;
            }
        }
        if (obj.Property("disabled") != null)
        {
            if (!(obj["disabled"] is JValue disabled) || disabled.Type != JTokenType.Boolean)
            {
                error = path + ".disabled must be true or false.";
                return false;
            }
            model.Disabled = (bool)disabled;
        }
        if (obj.Property("variants") != null)
        {
            if (!(obj["variants"] is JArray variants))
            {
                error = path + ".variants must be an array.";
                return false;
            }
            model.Variants = new List<ModelVariant>();
            for (var i = 0; i < variants.Count; i++)
            {
                if (!TryReadVariant(variants[i], path + ".variants[" + i + "]", out var variant, out error)) return false;
                model.Variants.Add(variant);
            }
        }
        return true;
    }

    private static bool TryReadVariant(JToken token, string path, out ModelVariant variant, out string error)
    {
        variant = new ModelVariant();
        error = "";
        if (!(token is JObject obj))
        {
            error = path + " must be a JSON object.";
            return false;
        }
        if (obj.Property("id") == null || !(obj["id"] is JValue idValue) || idValue.Type != JTokenType.String || string.IsNullOrEmpty((string?)idValue))
        {
            error = path + ".id must be a non-empty string.";
            return false;
        }
        variant.Id = (string)idValue!;
        foreach (var property in obj.Properties())
        {
            if (property.Name == "id") continue;
            if (property.Name == "settings")
            {
                if (!TryReadObject(property.Value, path + ".settings", out var settings, out error)) return false;
                variant.Settings = settings;
            }
            else if (property.Name == "headers")
            {
                if (!TryReadHeaders(property.Value, path + ".headers", out var headers, out error)) return false;
                variant.Headers = headers;
            }
            else if (property.Name == "body")
            {
                if (!TryReadObject(property.Value, path + ".body", out var body, out error)) return false;
                variant.Body = body;
            }
            else
            {
                // OpenCode accepts extra keys in the variant schema only through its overlay records;
                // a misspelled overlay name is far more likely a mistake than an extension.
                error = path + " has an unknown setting \"" + property.Name + "\". Use settings, headers or body.";
                return false;
            }
        }
        return true;
    }

    private static bool TryReadReasoning(JToken token, string path, out ReasoningConfig reasoning, out string error)
    {
        reasoning = new ReasoningConfig();
        error = "";
        if (!(token is JObject obj))
        {
            error = path + " must be a JSON object.";
            return false;
        }
        if (obj.Property("supported") == null || !(obj["supported"] is JValue supportedValue) || supportedValue.Type != JTokenType.Boolean)
        {
            error = path + ".supported must be true or false.";
            return false;
        }
        reasoning.Supported = (bool)supportedValue;
        if (!reasoning.Supported)
        {
            foreach (var property in obj.Properties())
            {
                if (property.Name == "supported") continue;
                error = path + "." + property.Name + " is only allowed when supported is true.";
                return false;
            }
            return true;
        }
        foreach (var property in obj.Properties())
        {
            switch (property.Name)
            {
                case "supported":
                    break;
                case "toggle":
                    if (!(property.Value is JValue toggle) || toggle.Type != JTokenType.Boolean)
                    {
                        error = path + ".toggle must be true or false.";
                        return false;
                    }
                    reasoning.Toggle = (bool)toggle;
                    break;
                case "effort":
                    if (!(property.Value is JArray efforts))
                    {
                        error = path + ".effort must be an array of strings.";
                        return false;
                    }
                    reasoning.Effort = new List<string>();
                    foreach (var item in efforts)
                    {
                        if (!(item is JValue effort) || effort.Type != JTokenType.String)
                        {
                            error = path + ".effort must contain only strings.";
                            return false;
                        }
                        reasoning.Effort.Add((string)effort!);
                    }
                    break;
                case "budget":
                    if (!(property.Value is JObject budget))
                    {
                        error = path + ".budget must be a JSON object.";
                        return false;
                    }
                    foreach (var item in budget.Properties())
                    {
                        if (item.Name != "min" && item.Name != "max")
                        {
                            error = path + ".budget has an unknown setting \"" + item.Name + "\".";
                            return false;
                        }
                        if (!(item.Value is JValue number) || number.Type != JTokenType.Integer)
                        {
                            error = path + ".budget." + item.Name + " must be an integer.";
                            return false;
                        }
                        if (item.Name == "min") reasoning.BudgetMin = number.Value<long>(); else reasoning.BudgetMax = number.Value<long>();
                    }
                    break;
                default:
                    error = path + " has an unknown setting \"" + property.Name + "\".";
                    return false;
            }
        }
        return true;
    }

    private static bool TryReadObject(JToken token, string path, out JObject? value, out string error)
    {
        value = null;
        error = "";
        if (!(token is JObject obj))
        {
            error = path + " must be a JSON object.";
            return false;
        }
        value = (JObject)obj.DeepClone();
        return true;
    }

    private static bool TryReadHeaders(JToken token, string path, out JObject? value, out string error)
    {
        value = null;
        error = "";
        if (!(token is JObject obj))
        {
            error = path + " must be a JSON object of header names to string values.";
            return false;
        }
        var headers = new JObject();
        foreach (var property in obj.Properties())
        {
            if (property.Name.Length == 0)
            {
                error = path + " contains an empty header name.";
                return false;
            }
            if (!(property.Value is JValue header) || header.Type != JTokenType.String)
            {
                error = path + "." + property.Name + " must be a string.";
                return false;
            }
            headers[property.Name] = (string)header!;
        }
        value = headers;
        return true;
    }
}

/// <summary>The exact overlay, header-merge, model-settings and config rules OpenCode applies to
/// providers, models and variants.</summary>
public static class ModelOverlays
{
    /// <summary>Provider-only settings keys: <c>Model.Settings</c> does not inherit them from a provider.</summary>
    public static readonly string[] ProviderOnlyKeys =
        { "baseURL", "apiKey", "authToken", "accessToken", "timeout", "headerTimeout", "chunkTimeout", "transport", "tls" };

    /// <summary>Deep-merges two JSON records the way OpenCode's <c>mergeOverlay</c> does: records recurse,
    /// arrays and scalars replace, JSON null replaces, key order is base then new overlay keys.</summary>
    public static JObject? MergeOverlay(JObject? baseObj, JObject? overlay)
    {
        if (baseObj == null) return overlay == null ? null : (JObject)overlay.DeepClone();
        if (overlay == null) return (JObject)baseObj.DeepClone();
        return MergeRecord(baseObj, overlay);
    }

    private static JObject MergeRecord(JObject baseObj, JObject overlay)
    {
        var result = new JObject();
        foreach (var property in baseObj.Properties()) result.Add(property.Name, property.Value.DeepClone());
        foreach (var property in overlay.Properties())
        {
            var existing = result.Property(property.Name, StringComparison.Ordinal);
            if (existing == null)
            {
                result.Add(property.Name, property.Value.DeepClone());
                continue;
            }
            if (existing.Value is JObject left && property.Value is JObject right)
                existing.Value = MergeRecord(left, right);
            else
                existing.Value = property.Value.DeepClone();
        }
        return result;
    }

    /// <summary>Merges header maps case-insensitively; a later value wins and keeps its original casing,
    /// at the first position the name appeared.</summary>
    public static JObject? MergeHeaders(JObject? baseHeaders, JObject? overlay)
    {
        if (baseHeaders == null) return overlay == null ? null : (JObject)overlay.DeepClone();
        if (overlay == null) return (JObject)baseHeaders.DeepClone();
        var ordered = new List<KeyValuePair<string, JToken>>();
        void Put(JProperty property)
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                if (string.Equals(ordered[i].Key, property.Name, StringComparison.OrdinalIgnoreCase))
                {
                    ordered[i] = new KeyValuePair<string, JToken>(property.Name, property.Value.DeepClone());
                    return;
                }
            }
            ordered.Add(new KeyValuePair<string, JToken>(property.Name, property.Value.DeepClone()));
        }
        foreach (var property in baseHeaders.Properties()) Put(property);
        foreach (var property in overlay.Properties()) Put(property);
        var result = new JObject();
        foreach (var entry in ordered) result.Add(entry.Key, entry.Value);
        return result;
    }

    /// <summary>Removes keys while preserving the order of everything left.</summary>
    public static JObject? Omit(JObject? source, params string[] keys)
    {
        if (source == null) return null;
        var result = new JObject();
        foreach (var property in source.Properties())
            if (!keys.Contains(property.Name, StringComparer.Ordinal))
                result.Add(property.Name, property.Value.DeepClone());
        return result;
    }

    /// <summary>Strips provider-only keys, as <c>Provider.modelSettings</c> does.</summary>
    public static JObject? ModelSettings(JObject? settings) => Omit(settings, ProviderOnlyKeys);

    /// <summary>A variant cannot change the prompt cache and cannot introduce provider-only keys.</summary>
    public static JObject? VariantSettings(JObject? settings) =>
        Omit(settings, new[] { "cache" }.Concat(ProviderOnlyKeys).ToArray());
}

public sealed class ModelReference
{
    public string ProviderId { get; set; } = "";
    public string ModelId { get; set; } = "";
    /// <summary>Null when no variant was named; otherwise the exact text after <c>#</c>.</summary>
    public string? Variant { get; set; }

    /// <summary>Parses OpenCode's <c>providerID/modelID#variant</c> form. The first slash separates the
    /// provider, model ids may contain slashes, and the first <c>#</c> after it starts the variant.</summary>
    public static ModelReference Parse(string input)
    {
        input ??= "";
        var providerEnd = input.IndexOf('/');
        if (providerEnd <= 0) throw new FormatException("Invalid model reference: " + input);
        var providerId = input.Substring(0, providerEnd);
        var variantStart = input.IndexOf('#', providerEnd + 1);
        var id = input.Substring(providerEnd + 1, variantStart == -1 ? input.Length - (providerEnd + 1) : variantStart - (providerEnd + 1));
        var variant = variantStart == -1 ? null : input.Substring(variantStart + 1);
        if (id.Length == 0 || providerId.IndexOf('#') >= 0 || (variant != null && (variant.Length == 0 || variant.IndexOf('#') >= 0)))
            throw new FormatException("Invalid model reference: " + input);
        return new ModelReference { ProviderId = providerId, ModelId = id, Variant = variant };
    }
}

public sealed class ModelReferenceException : Exception
{
    public ModelReferenceException(string message) : base(message) { }
}

public sealed class ModelVariantException : Exception
{
    public ModelVariantException(string providerId, string modelId, string variant)
        : base(ModelVariantErrors.VariantUnavailable(providerId, modelId, variant))
    {
        ProviderId = providerId;
        ModelId = modelId;
        Variant = variant;
    }
    public string ProviderId { get; }
    public string ModelId { get; }
    public string Variant { get; }
}

/// <summary>The exact error sentences OpenCode uses when a model or variant reference cannot be resolved.</summary>
public static class ModelVariantErrors
{
    public static string InvalidModel(string input) =>
        "Invalid model \"" + input + "\". Use \"providerID/modelID\" or \"providerID/modelID#variant\".";
    public static string ModelNotAvailable(string providerId, string modelId) =>
        "Model \"" + providerId + "/" + modelId + "\" is not available. Use the models tool to see what is available.";
    public static string NoVariants(string providerId, string modelId) =>
        "Model \"" + providerId + "/" + modelId + "\" has no variants. Omit the variant.";
    public static string VariantNotAvailable(string providerId, string modelId, string variant, IEnumerable<string> available) =>
        "Variant \"" + variant + "\" is not available for \"" + providerId + "/" + modelId + "\". Available: " + string.Join(", ", available) + ".";
    public static string VariantUnavailable(string providerId, string modelId, string variant) =>
        "Variant unavailable for " + providerId + "/" + modelId + ": " + variant;
}

public static class ModelReferences
{
    /// <summary>Resolves a reference against a model lookup that returns null when the model is absent,
    /// or its variant ids (possibly empty) when it is present.</summary>
    public static ModelReference Resolve(string input, Func<string, string, IReadOnlyList<string>?> lookup)
    {
        ModelReference reference;
        try { reference = ModelReference.Parse(input); }
        catch (FormatException) { throw new ModelReferenceException(ModelVariantErrors.InvalidModel(input)); }
        var variants = lookup(reference.ProviderId, reference.ModelId);
        if (variants == null) throw new ModelReferenceException(ModelVariantErrors.ModelNotAvailable(reference.ProviderId, reference.ModelId));
        if (reference.Variant != null && !variants.Contains(reference.Variant, StringComparer.Ordinal))
            throw new ModelReferenceException(variants.Count == 0
                ? ModelVariantErrors.NoVariants(reference.ProviderId, reference.ModelId)
                : ModelVariantErrors.VariantNotAvailable(reference.ProviderId, reference.ModelId, reference.Variant, variants));
        return reference;
    }
}

/// <summary>How the extension stores a selected model and its variant. The model key is
/// <c>serverGuid:modelId</c>; a non-default variant is appended as <c>#variant</c>, matching OpenCode's
/// selector syntax. <c>#default</c> clears the variant to no suffix.</summary>
public static class ModelSelection
{
    public static string NormalizeVariant(string? variant) =>
        string.IsNullOrEmpty(variant) || string.Equals(variant, "default", StringComparison.Ordinal) ? "" : variant!;

    public static string Compose(string baseKey, string? variant)
    {
        if (string.IsNullOrEmpty(baseKey)) return "";
        var normalized = NormalizeVariant(variant);
        return normalized.Length == 0 ? baseKey : baseKey + "#" + normalized;
    }

    public static void Split(string? selectedKey, out string baseKey, out string variant)
    {
        selectedKey ??= "";
        var colon = selectedKey.IndexOf(':');
        var hash = selectedKey.IndexOf('#', colon >= 0 ? colon + 1 : 0);
        if (hash < 0)
        {
            baseKey = selectedKey;
            variant = "";
            return;
        }
        baseKey = selectedKey.Substring(0, hash);
        variant = NormalizeVariant(selectedKey.Substring(hash + 1));
    }

    public static string SplitKey(string? selectedKey) { Split(selectedKey, out var baseKey, out _); return baseKey; }
    public static string SplitVariant(string? selectedKey) { Split(selectedKey, out _, out var variant); return variant; }
}

/// <summary>Builds, overlays and resolves model variants.</summary>
public static class ModelVariants
{
    public const string DefaultProviderId = "litellm";
    private static readonly string[] DefaultEfforts = { "low", "medium", "high" };

    /// <summary>The default reasoning variants of an OpenAI-compatible model: low, medium and high effort.</summary>
    public static List<ModelVariant> DefaultReasoningVariants() => Efforts(DefaultEfforts);

    /// <summary>Builds variants from <c>capabilities.reasoning</c>. For the LiteLLM OpenAI-compatible
    /// package only an explicit effort array produces variants; toggle and budget have no protocol here,
    /// and <c>default</c> is a provider default rather than a variant.</summary>
    public static List<ModelVariant> ResolveReasoningVariants(ReasoningConfig? reasoning)
    {
        if (reasoning == null || !reasoning.Supported) return new List<ModelVariant>();
        if (reasoning.Effort == null) return new List<ModelVariant>();
        return Efforts(reasoning.Effort.Where(value => value != "default"));
    }

    private static List<ModelVariant> Efforts(IEnumerable<string> values)
    {
        var result = new List<ModelVariant>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (!seen.Add(value)) continue;
            result.Add(new ModelVariant { Id = value, Settings = new JObject { ["reasoningEffort"] = value } });
        }
        return result;
    }

    private static ModelVariant CloneVariant(ModelVariant variant) => new ModelVariant
    {
        Id = variant.Id,
        Settings = (JObject?)variant.Settings?.DeepClone(),
        Headers = (JObject?)variant.Headers?.DeepClone(),
        Body = (JObject?)variant.Body?.DeepClone()
    };

    private static void MergeConfiguredVariant(List<ModelVariant> variants, ModelVariant configured)
    {
        var existing = variants.FirstOrDefault(v => string.Equals(v.Id, configured.Id, StringComparison.Ordinal));
        if (existing == null)
        {
            variants.Add(CloneVariant(configured));
            return;
        }
        if (configured.Settings != null) existing.Settings = ModelOverlays.MergeOverlay(existing.Settings, configured.Settings);
        if (configured.Headers != null) existing.Headers = ModelOverlays.MergeHeaders(existing.Headers, configured.Headers);
        if (configured.Body != null) existing.Body = ModelOverlays.MergeOverlay(existing.Body, configured.Body);
    }

    /// <summary>Applies a server's parsed configuration to discovered models and adds configured models
    /// the server did not list. The result is the unselected model: provider, then model overlays, with
    /// the final variant list ready to be selected by <see cref="WithVariant"/>.</summary>
    public static IReadOnlyList<ModelInfo> ApplyConfig(IReadOnlyList<ModelInfo> discovered, ServerConfiguration server, ServerModelConfig config)
    {
        var result = new List<ModelInfo>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in discovered)
        {
            if (source == null) continue;
            known.Add(source.Id);
            config.Models.TryGetValue(source.Id, out var modelConfig);
            if (modelConfig?.Disabled == true) continue;
            result.Add(BuildModel(source, server, config, modelConfig, false));
        }
        foreach (var pair in config.Models)
        {
            if (known.Contains(pair.Key) || pair.Value.Disabled == true) continue;
            var template = new ModelInfo { Id = pair.Key, ServerId = server.Id, ServerName = server.Name };
            result.Add(BuildModel(template, server, config, pair.Value, true));
        }
        return result;
    }

    private static ModelInfo BuildModel(ModelInfo source, ServerConfiguration server, ServerModelConfig providerConfig, ModelConfig? modelConfig, bool custom)
    {
        var variants = source.Variants == null
            ? new List<ModelVariant>()
            : source.Variants.Select(CloneVariant).ToList();
        if (modelConfig != null)
        {
            if (modelConfig.Reasoning != null)
                variants = ResolveReasoningVariants(modelConfig.Reasoning);
            else if (custom && modelConfig.Variants == null)
                variants = DefaultReasoningVariants();
            if (modelConfig.Variants != null)
                foreach (var configured in modelConfig.Variants)
                    MergeConfiguredVariant(variants, configured);
        }
        else if (custom)
        {
            variants = DefaultReasoningVariants();
        }

        var modelSettings = ModelOverlays.ModelSettings(source.Settings);
        if (modelConfig?.Settings != null)
            modelSettings = ModelOverlays.MergeOverlay(modelSettings, modelConfig.Settings);
        var settings = ModelOverlays.MergeOverlay(
            ModelOverlays.ModelSettings(providerConfig.Settings),
            ModelOverlays.ModelSettings(modelSettings));

        var modelHeaders = ModelOverlays.MergeHeaders(source.Headers, modelConfig?.Headers);
        var headers = ModelOverlays.MergeHeaders(providerConfig.Headers, modelHeaders);

        var modelBody = ModelOverlays.MergeOverlay(source.Body, modelConfig?.Body);
        var body = ModelOverlays.MergeOverlay(providerConfig.Body, modelBody);

        // OpenCode's Model.Info.default gives a configured model that is not in the catalog 200k context,
        // 32k output, JSON tools and text/image input.
        var context = custom && source.ContextWindowTokens <= 0 ? 200_000 : source.ContextWindowTokens;
        if (modelConfig?.LimitContext != null) context = modelConfig.LimitContext.Value;
        var output = custom && source.OutputWindowTokens <= 0 ? 32_000 : source.OutputWindowTokens;
        if (modelConfig?.LimitOutput != null) output = modelConfig.LimitOutput.Value;

        return new ModelInfo
        {
            ContextWindowTokens = context,
            OutputWindowTokens = output,
            SupportsTools = custom || source.SupportsTools,
            SupportsVision = custom || source.SupportsVision,
            SupportsPdf = !custom && source.SupportsPdf,
            SupportsReasoning = modelConfig?.Reasoning?.Supported ?? source.SupportsReasoning,
            IsClaude = source.IsClaude,
            InputCostPerMillion = source.InputCostPerMillion,
            OutputCostPerMillion = source.OutputCostPerMillion,
            CacheReadCostPerMillion = source.CacheReadCostPerMillion,
            CacheWriteCostPerMillion = source.CacheWriteCostPerMillion,
            Id = source.Id,
            ApiModelId = modelConfig?.ModelId ?? source.ApiModelId,
            DisplayName = modelConfig?.Name ?? source.DisplayName,
            ServerId = source.ServerId == Guid.Empty ? server.Id : source.ServerId,
            ServerName = string.IsNullOrEmpty(source.ServerName) ? server.Name : source.ServerName,
            OwnedBy = source.OwnedBy,
            Variants = variants,
            Settings = settings,
            Headers = headers,
            Body = body
        };
    }

    /// <summary>Resolves a stored selection (<c>serverGuid:modelId</c> with an optional <c>#variant</c>) against
    /// a model list. Returns null when no model has that key; an unknown variant throws the same sentence as
    /// <see cref="WithVariant"/>.</summary>
    public static ModelInfo? ResolveSelected(IReadOnlyList<ModelInfo> models, string? selectedKey)
    {
        ModelSelection.Split(selectedKey, out var baseKey, out var variant);
        if (baseKey.Length == 0) return null;
        var model = models.FirstOrDefault(m => string.Equals(m.Key, baseKey, StringComparison.Ordinal));
        if (model == null) return null;
        return WithVariant(model, variant);
    }

    /// <summary>Applies the selected variant to an already provider/model-overlaid model. <c>default</c>
    /// and an empty id clear the variant. Variant settings drop <c>cache</c> and provider-only keys.
    /// </summary>
    public static ModelInfo WithVariant(ModelInfo model, string? variantId, string? providerId = null)
    {
        var id = ModelSelection.NormalizeVariant(variantId);
        var variant = string.IsNullOrEmpty(id) ? null : model.Variants?.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(id) && variant == null)
            throw new ModelVariantException(providerId ?? DefaultProviderId, model.Id, id);
        var copy = new ModelInfo
        {
            ContextWindowTokens = model.ContextWindowTokens,
            OutputWindowTokens = model.OutputWindowTokens,
            SupportsTools = model.SupportsTools,
            SupportsVision = model.SupportsVision,
            SupportsPdf = model.SupportsPdf,
            SupportsReasoning = model.SupportsReasoning,
            IsClaude = model.IsClaude,
            InputCostPerMillion = model.InputCostPerMillion,
            OutputCostPerMillion = model.OutputCostPerMillion,
            CacheReadCostPerMillion = model.CacheReadCostPerMillion,
            CacheWriteCostPerMillion = model.CacheWriteCostPerMillion,
            Id = model.Id,
            ApiModelId = model.ApiModelId,
            DisplayName = model.DisplayName,
            ServerId = model.ServerId,
            ServerName = model.ServerName,
            OwnedBy = model.OwnedBy,
            Variants = model.Variants == null ? new List<ModelVariant>() : model.Variants.Select(CloneVariant).ToList(),
            VariantId = variant?.Id ?? "",
            Settings = (JObject?)model.Settings?.DeepClone(),
            Headers = (JObject?)model.Headers?.DeepClone(),
            Body = (JObject?)model.Body?.DeepClone()
        };
        if (variant == null) return copy;
        copy.Settings = ModelOverlays.MergeOverlay(copy.Settings, ModelOverlays.VariantSettings(variant.Settings));
        copy.Headers = ModelOverlays.MergeHeaders(copy.Headers, variant.Headers);
        copy.Body = ModelOverlays.MergeOverlay(copy.Body, variant.Body);
        return copy;
    }
}
