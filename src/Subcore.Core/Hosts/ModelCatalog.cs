using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public sealed record CatalogModel(string Provider, string Id, string Name, string Tier);

/// <summary>
/// The models offered in pickers. The built-in list always works on its own; lists that installed
/// tools keep on disk only add to it, so no particular tool has to be present.
/// </summary>
public sealed class ModelCatalog
{
    private static readonly CatalogModel[] BuiltInModels =
    [
        new("claude", "opus", "Claude Opus, latest", "deep"),
        new("claude", "sonnet", "Claude Sonnet, latest", "balanced"),
        new("claude", "haiku", "Claude Haiku, latest", "fast"),
        new("claude", "fable", "Claude Fable, latest", "deep"),
        new("claude", "claude-opus-5-5", "Claude Opus 5.5", "deep"),
        new("claude", "claude-sonnet-5-5", "Claude Sonnet 5.5", "balanced"),
        new("claude", "claude-haiku-5-5", "Claude Haiku 5.5", "fast"),
        new("claude", "claude-fable-5-2", "Claude Fable 5.2", "deep"),
        new("codex", "gpt-6.3-astra", "GPT-6.3 Astra", "deep"),
        new("codex", "gpt-6.1-sol", "GPT-6.1 Sol", "balanced"),
        new("codex", "gpt-6-luna", "GPT-6 Luna", "fast"),
        new("antigravity", "gemini-4-neon", "Gemini 4 Neon", "deep"),
        new("antigravity", "gemini-4-carbon", "Gemini 4 Carbon", "balanced"),
        new("antigravity", "gemini-4-hydrogen", "Gemini 4 Hydrogen", "fast"),
        new("opencode", "anthropic/claude-opus-5-5", "Claude Opus 5.5", "deep"),
        new("opencode", "anthropic/claude-sonnet-5-5", "Claude Sonnet 5.5", "balanced"),
        new("opencode", "anthropic/claude-haiku-5-5", "Claude Haiku 5.5", "fast"),
        new("opencode", "openai/gpt-6.3-astra", "GPT-6.3 Astra", "deep"),
        new("opencode", "openai/gpt-6.1-sol", "GPT-6.1 Sol", "balanced"),
        new("opencode", "openai/gpt-6-luna", "GPT-6 Luna", "fast"),
    ];

    private static readonly string[] FastMarkers = ["haiku", "hydrogen", "luna", "flash", "-mini", "nano", "lite", "spark"];
    private static readonly string[] BalancedMarkers = ["sonnet", "carbon", "-sol", "terra"];
    private static readonly string[] OpenCodeConfigFiles = ["opencode.json", "opencode.jsonc"];
    private static readonly JsonDocumentOptions ReadJsonOptions = new()
    {
        AllowDuplicateProperties = true,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static ModelCatalog BuiltIn { get; } = new(BuiltInModels, []);

    private ModelCatalog(IReadOnlyList<CatalogModel> models, IReadOnlyList<string> problems)
    {
        Models = models;
        Providers = models.Select(m => m.Provider).Distinct(StringComparer.Ordinal).ToArray();
        Problems = problems;
    }

    public IReadOnlyList<CatalogModel> Models { get; }

    public IReadOnlyList<string> Providers { get; }

    public IReadOnlyList<string> Problems { get; }

    public CatalogModel? Find(string? provider, string? id)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(id))
            return null;

        var key = T3CodeSettings.CanonicalProviderKey(provider);
        return Models.FirstOrDefault(m =>
            string.Equals(m.Provider, key, StringComparison.Ordinal)
            && string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public static ModelCatalog Load(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);

        var found = new List<CatalogModel>(BuiltInModels);
        var problems = new List<string>();
        AddCodexCache(host, found, problems);
        AddOpenCodeConfig(host, found, problems);
        AddT3Caches(host, found, problems);
        AddT3Manifest(host, found, problems);

        var seen = new HashSet<(string, string)>();
        var unique = found.Where(m => seen.Add((m.Provider, m.Id.ToLowerInvariant()))).ToList();
        var providerOrder = unique.Select(m => m.Provider).Distinct(StringComparer.Ordinal).ToList();
        return new ModelCatalog([.. unique.OrderBy(m => providerOrder.IndexOf(m.Provider))], problems);
    }

    public static string ProviderLabel(string? provider) =>
        T3CodeSettings.CanonicalProviderKey(provider ?? string.Empty) switch
        {
            "claude" => "Claude",
            "codex" => "Codex",
            "antigravity" => "Antigravity",
            "opencode" => "OpenCode",
            "cursor" => "Cursor",
            "" => "Any",
            var other => other,
        };

    /// <summary>The speed class of a model ID. Antigravity and tier-only hosts route by it.</summary>
    public static string GuessTier(string modelId)
    {
        ArgumentNullException.ThrowIfNull(modelId);

        var id = modelId.ToLowerInvariant();
        if (FastMarkers.Any(marker => id.Contains(marker, StringComparison.Ordinal)))
            return "fast";
        return BalancedMarkers.Any(marker => id.Contains(marker, StringComparison.Ordinal)) ? "balanced" : "deep";
    }

    private static void AddCodexCache(HostEnvironment host, List<CatalogModel> found, List<string> problems)
    {
        var codexHome = host.Variable("CODEX_HOME") is { } dir ? host.FullPath(dir, host.Home) : Path.Combine(host.Home, ".codex");
        if (ReadObject(Path.Combine(codexHome, "models_cache.json"), problems)?["models"] is not JsonArray models)
            return;

        foreach (var model in models.OfType<JsonObject>())
        {
            if (Text(model, "visibility") is not "hide")
                Add(found, "codex", Text(model, "slug"), Text(model, "display_name"));
        }
    }

    private static void AddOpenCodeConfig(HostEnvironment host, List<CatalogModel> found, List<string> problems)
    {
        var dir = Path.Combine(host.ConfigHome, "opencode");
        foreach (var fileName in OpenCodeConfigFiles)
        {
            if (ReadObject(Path.Combine(dir, fileName), problems)?["provider"] is not JsonObject providers)
                continue;

            foreach (var (providerId, node) in providers)
            {
                if ((node as JsonObject)?["models"] is not JsonObject models)
                    continue;

                foreach (var (modelId, details) in models)
                {
                    if (details is JsonObject model)
                        Add(found, "opencode", $"{providerId}/{modelId}", Text(model, "name"));
                }
            }
        }
    }

    private static void AddT3Caches(HostEnvironment host, List<CatalogModel> found, List<string> problems)
    {
        var dir = Path.Combine(T3CodeSettings.ResolveBaseDir(host), "caches");
        if (!Directory.Exists(dir))
            return;

        string[] files;
        try
        {
            files = Directory.GetFiles(dir, "*.json");
        }
        catch (UnauthorizedAccessException)
        {
            problems.Add($"Skipped {dir}: permission denied.");
            return;
        }
        catch (IOException)
        {
            problems.Add($"Skipped {dir}: could not read directory.");
            return;
        }

        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            if (ReadObject(file, problems) is { } root && Text(root, "driver") is { } driver && root["models"] is JsonArray models)
                AddSlugs(found, driver, models);
        }
    }

    private static void AddT3Manifest(HostEnvironment host, List<CatalogModel> found, List<string> problems)
    {
        var path = Path.Combine(T3CodeSettings.ResolveBaseDir(host), "userdata", "model-manifest.json");
        if ((ReadObject(path, problems)?["manifest"] as JsonObject)?["providers"] is not JsonObject providers)
            return;

        foreach (var (driver, node) in providers)
        {
            if ((node as JsonObject)?["models"] is JsonArray models)
                AddSlugs(found, driver, models.OfType<JsonObject>().Where(m => Text(m, "status") is not "legacy"));
        }
    }

    private static void AddSlugs(List<CatalogModel> found, string driver, IEnumerable<JsonNode?> models)
    {
        var provider = T3CodeSettings.CanonicalProviderKey(driver);
        foreach (var model in models.OfType<JsonObject>())
            Add(found, provider, Text(model, "slug"), Text(model, "name"));
    }

    private static void Add(List<CatalogModel> found, string provider, string? id, string? name)
    {
        if (!ModelRoutingValidator.IsValidProvider(provider) || id is null or "default" || !ModelRoutingValidator.IsValidModelId(id))
            return;

        found.Add(new CatalogModel(provider, id, string.IsNullOrWhiteSpace(name) ? id : name.Trim(), GuessTier(id)));
    }

    private static string? Text(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value)
            return null;

        try
        {
            return value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
                ? text.Trim()
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonObject? ReadObject(string path, List<string> problems)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), ReadJsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? MaterializeObject(document.RootElement)
                : null;
        }
        catch (JsonException e)
        {
            var location = e.LineNumber is long line ? $" (line {line + 1})" : string.Empty;
            problems.Add($"Skipped {path}: not valid JSON{location}.");
            return null;
        }
        catch (InvalidOperationException)
        {
            problems.Add($"Skipped {path}: not valid JSON.");
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            problems.Add($"Skipped {path}: permission denied.");
            return null;
        }
        catch (IOException)
        {
            problems.Add($"Skipped {path}: could not read file.");
            return null;
        }
    }

    private static JsonNode? Materialize(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => MaterializeObject(element),
        JsonValueKind.Array => MaterializeArray(element),
        JsonValueKind.String => TryGetString(element) is { } text ? JsonValue.Create(text) : null,
        JsonValueKind.Number => element.TryGetDouble(out var number) ? JsonValue.Create(number) : JsonValue.Create(0),
        JsonValueKind.True => JsonValue.Create(true),
        JsonValueKind.False => JsonValue.Create(false),
        _ => null,
    };

    private static JsonObject MaterializeObject(JsonElement element)
    {
        var obj = new JsonObject();
        foreach (var prop in element.EnumerateObject())
            obj[prop.Name] = Materialize(prop.Value);
        return obj;
    }

    private static JsonArray MaterializeArray(JsonElement element)
    {
        var arr = new JsonArray();
        foreach (var item in element.EnumerateArray())
            arr.Add(Materialize(item));
        return arr;
    }

    private static string? TryGetString(JsonElement element)
    {
        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
