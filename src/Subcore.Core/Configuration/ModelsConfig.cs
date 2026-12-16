using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Subcore.Core.Mods;

namespace Subcore.Core.Configuration;

public sealed record ModelsConfig
{
    public bool Enabled { get; init; }

    /// <summary>Works on its own: it does not need model routing to be enabled.</summary>
    public ParallelConfig? Parallel { get; init; }

    public IReadOnlyDictionary<string, ModelTargetConfig> Aliases { get; init => field = value ?? field; } = new Dictionary<string, ModelTargetConfig>();

    public IReadOnlyDictionary<string, RoleBindingConfig> Roles { get; init => field = value ?? field; } = new Dictionary<string, RoleBindingConfig>();
}

public sealed record ModelTargetConfig
{
    public string? Use { get; init; }

    public string? Provider { get; init; }

    public string? Model { get; init; }

    public string? Tier { get; init; }

    public string? Effort { get; init; }
}

[JsonConverter(typeof(RoleFallbackConfigConverter))]
public sealed record RoleFallbackConfig
{
    public string? Use { get; init; }

    public string? Provider { get; init; }

    public string? Model { get; init; }

    public string? Tier { get; init; }

    public string? Effort { get; init; }
}

public sealed class RoleFallbackConfigConverter : JsonConverter<RoleFallbackConfig>
{
    public override RoleFallbackConfig? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType == JsonTokenType.String)
            return new RoleFallbackConfig { Use = reader.GetString() };

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"Expected a string alias name or object for {nameof(RoleFallbackConfig)}, got {reader.TokenType}.");

        string? use = null;
        string? provider = null;
        string? model = null;
        string? tier = null;
        string? effort = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return new RoleFallbackConfig
                {
                    Use = use,
                    Provider = provider,
                    Model = model,
                    Tier = tier,
                    Effort = effort,
                };
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException($"Expected property name in {nameof(RoleFallbackConfig)}, got {reader.TokenType}.");

            var propertyName = reader.GetString();
            if (!reader.Read())
                throw new JsonException($"Unexpected end of JSON while reading {nameof(RoleFallbackConfig)}.");

            var value = ReadOptionalString(ref reader, propertyName);
            switch (propertyName)
            {
                case "use":
                    use = value;
                    break;
                case "provider":
                    provider = value;
                    break;
                case "model":
                    model = value;
                    break;
                case "tier":
                    tier = value;
                    break;
                case "effort":
                    effort = value;
                    break;
                default:
                    throw new JsonException($"The JSON property '{propertyName}' could not be mapped to {nameof(RoleFallbackConfig)}.");
            }
        }

        throw new JsonException($"Unexpected end of JSON while reading {nameof(RoleFallbackConfig)}.");
    }

    public override void Write(Utf8JsonWriter writer, RoleFallbackConfig value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (value.Use is not null
            && value.Provider is null
            && value.Model is null
            && value.Tier is null
            && value.Effort is null)
        {
            writer.WriteStringValue(value.Use);
            return;
        }

        writer.WriteStartObject();
        if (value.Use is not null)
            writer.WriteString("use", value.Use);
        if (value.Provider is not null)
            writer.WriteString("provider", value.Provider);
        if (value.Model is not null)
            writer.WriteString("model", value.Model);
        if (value.Tier is not null)
            writer.WriteString("tier", value.Tier);
        if (value.Effort is not null)
            writer.WriteString("effort", value.Effort);
        writer.WriteEndObject();
    }

    private static string? ReadOptionalString(ref Utf8JsonReader reader, string? propertyName) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.String => reader.GetString(),
            _ => throw new JsonException($"Property '{propertyName}' on {nameof(RoleFallbackConfig)} must be a string or null."),
        };
}

public sealed record RoleBindingConfig
{
    public string? Use { get; init; }

    public string? Provider { get; init; }

    public string? Model { get; init; }

    public string? Tier { get; init; }

    public string? Effort { get; init; }

    public RoleFallbackConfig? Fallback { get; init; }

    public bool? ReadOnly { get; init; }
}

public sealed record ModModelsConfig
{
    public bool? Enabled { get; init; }

    public ParallelConfig? Parallel { get; init; }

    public IReadOnlyDictionary<string, ModelTargetConfig> Aliases { get; init => field = value ?? field; } = new Dictionary<string, ModelTargetConfig>();

    public IReadOnlyDictionary<string, RoleBindingConfig> Roles { get; init => field = value ?? field; } = new Dictionary<string, RoleBindingConfig>();

    /// <summary>Null when nothing is set, so a mod that overrides nothing keeps no "models" object in its file.</summary>
    public ModModelsConfig? NullIfEmpty() =>
        Enabled is null && Parallel is null && Aliases.Count == 0 && Roles.Count == 0 ? null : this;
}

public sealed record RoleDefinition(string Name, bool DefaultReadOnly, bool EnforceReadOnly, string Summary);

public static class BuiltInRoles
{
    private static readonly RoleDefinition[] Definitions =
    [
        new("architect", DefaultReadOnly: true, EnforceReadOnly: true, "Strictly read-only architecture, design, and task breakdown; never writes production code."),
        new("implementer", DefaultReadOnly: false, EnforceReadOnly: false, "Scoped C#/Harmony/XML implementation."),
        new("designer", DefaultReadOnly: false, EnforceReadOnly: false, "RimWorld IMGUI, Starlight docs, and web/Workshop UI design."),
        new("artist", DefaultReadOnly: false, EnforceReadOnly: false, "RimWorld 1.7 2D art, sprites, masks, and Preview.png."),
        new("navigator", DefaultReadOnly: true, EnforceReadOnly: false, "Read-only vanilla C#/IL navigation."),
        new("researcher", DefaultReadOnly: true, EnforceReadOnly: false, "Read-only XML def and field research."),
        new("reviewer", DefaultReadOnly: true, EnforceReadOnly: false, "Read-only code, XML, Harmony, and conflict review."),
        new("triager", DefaultReadOnly: true, EnforceReadOnly: false, "Read-only log, test, and live crash triage."),
        new("runner", DefaultReadOnly: false, EnforceReadOnly: false, "Scenario-scoped test authoring and execution."),
        new("migrator", DefaultReadOnly: false, EnforceReadOnly: false, "Build-update impact analysis and scoped migration."),
        new("publisher", DefaultReadOnly: true, EnforceReadOnly: false, "Read-only release lint, docs, and Workshop pre-flight."),
    ];

    private static readonly Dictionary<string, RoleDefinition> ByName = Definitions.ToDictionary(r => r.Name, StringComparer.Ordinal);

    public static IReadOnlyList<RoleDefinition> All => Definitions;

    public static bool TryGet(string name, [NotNullWhen(true)] out RoleDefinition? definition) =>
        ByName.TryGetValue(name, out definition);

    public static bool IsBuiltIn(string name) => ByName.ContainsKey(name);
}

public static partial class ModelRoutingValidator
{
    public const string ArchitectRoleName = "architect";

    public static readonly IReadOnlyList<string> AllowedTiers = ["fast", "balanced", "deep", "inherit"];
    public static readonly IReadOnlyList<string> AllowedEfforts = ["none", "low", "medium", "high", "xhigh", "max", "ultrathink"];

    private static readonly HashSet<string> AllowedTierSet = new(AllowedTiers, StringComparer.Ordinal);
    private static readonly HashSet<string> AllowedEffortSet = new(AllowedEfforts, StringComparer.Ordinal);

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,47}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9._-]{0,47}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderRegex();

    [GeneratedRegex("^[a-zA-Z0-9](?:[a-zA-Z0-9._/:@+-]{0,126}[a-zA-Z0-9._/@+-])?$", RegexOptions.CultureInvariant)]
    private static partial Regex ModelIdRegex();

    public static void ValidateGlobal(SubcoreConfig config, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Models is null)
            return;

        ValidateSection(
            config.Models.Aliases,
            config.Models.Roles,
            requireLocalAliases: true,
            sourceLabel: path is null ? "config.json" : path);
        ParallelWork.Validate(config.Models.Parallel, path ?? "config.json");
    }

    public static void ValidateMod(ModConfig config, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Models is null)
            return;

        ValidateSection(
            config.Models.Aliases,
            config.Models.Roles,
            requireLocalAliases: false,
            sourceLabel: path is null ? ModConfig.FileName : path);
        ParallelWork.Validate(config.Models.Parallel, path ?? ModConfig.FileName);
    }

    public static bool IsValidIdentifier(string? value) => value is not null && IdentifierRegex().IsMatch(value);

    public static bool IsValidModelId(string? value) => value is not null && ModelIdRegex().IsMatch(value);

    public static bool IsValidProvider(string? value) => value is not null && ProviderRegex().IsMatch(value);

    private static void ValidateSection(
        IReadOnlyDictionary<string, ModelTargetConfig> aliases,
        IReadOnlyDictionary<string, RoleBindingConfig> roles,
        bool requireLocalAliases,
        string sourceLabel)
    {
        foreach (var (aliasName, target) in aliases)
        {
            ValidateIdentifier(aliasName, "alias name", sourceLabel);
            if (target is null)
                throw new SubcoreException($"Alias '{aliasName}' in {sourceLabel} cannot be null.");

            ValidateTargetShape(
                context: $"alias '{aliasName}' in {sourceLabel}",
                use: target.Use,
                provider: target.Provider,
                model: target.Model,
                tier: target.Tier,
                effort: target.Effort);

            if (requireLocalAliases && target.Use is not null && !aliases.ContainsKey(target.Use))
                throw new SubcoreException($"Alias '{aliasName}' in {sourceLabel} references unknown alias '{target.Use}'.");
        }

        ValidateAliasCycles(aliases, sourceLabel);

        foreach (var (roleName, binding) in roles)
        {
            ValidateIdentifier(roleName, "role name", sourceLabel);
            if (binding is null)
                throw new SubcoreException($"Role '{roleName}' in {sourceLabel} cannot be null.");

            if (string.Equals(roleName, ArchitectRoleName, StringComparison.Ordinal) && binding.ReadOnly == false)
                throw new SubcoreException($"Role '{ArchitectRoleName}' in {sourceLabel} is strictly read-only and cannot set read_only to false.");

            ValidateTargetShape(
                context: $"role '{roleName}' in {sourceLabel}",
                use: binding.Use,
                provider: binding.Provider,
                model: binding.Model,
                tier: binding.Tier,
                effort: binding.Effort);

            if (requireLocalAliases && binding.Use is not null && !aliases.ContainsKey(binding.Use))
                throw new SubcoreException($"Role '{roleName}' in {sourceLabel} references unknown alias '{binding.Use}'.");

            if (binding.Fallback is not null)
            {
                ValidateTargetShape(
                    context: $"fallback for role '{roleName}' in {sourceLabel}",
                    use: binding.Fallback.Use,
                    provider: binding.Fallback.Provider,
                    model: binding.Fallback.Model,
                    tier: binding.Fallback.Tier,
                    effort: binding.Fallback.Effort);

                if (requireLocalAliases && binding.Fallback.Use is not null && !aliases.ContainsKey(binding.Fallback.Use))
                    throw new SubcoreException($"Fallback for role '{roleName}' in {sourceLabel} references unknown alias '{binding.Fallback.Use}'.");

                if (binding.Use is not null
                    && binding.Fallback.Use is not null
                    && string.Equals(binding.Use, binding.Fallback.Use, StringComparison.Ordinal))
                {
                    if (requireLocalAliases)
                    {
                        var aliasEffort = ResolveAliasEffort(binding.Use, aliases);
                        var primaryEffort = binding.Effort ?? aliasEffort;
                        var fallbackEffort = binding.Fallback.Effort ?? aliasEffort;
                        if (string.Equals(primaryEffort, fallbackEffort, StringComparison.Ordinal))
                        {
                            throw new SubcoreException(
                                $"Role '{roleName}' in {sourceLabel} cannot use the same alias '{binding.Use}' with the same effective effort '{primaryEffort ?? "(default)"}' for both its primary target and its fallback.");
                        }
                    }
                    else if ((binding.Effort is null && binding.Fallback.Effort is null)
                        || (binding.Effort is not null && binding.Fallback.Effort is not null && string.Equals(binding.Effort, binding.Fallback.Effort, StringComparison.Ordinal)))
                    {
                        throw new SubcoreException(
                            $"Role '{roleName}' in {sourceLabel} cannot use the same alias '{binding.Use}' with the same effective effort '{binding.Effort ?? "(default)"}' for both its primary target and its fallback.");
                    }
                }
            }
        }
    }

    internal static void ValidateAliasCycles(IReadOnlyDictionary<string, ModelTargetConfig> aliases, string sourceLabel)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<string>();

        foreach (var aliasName in aliases.Keys)
        {
            if (state.GetValueOrDefault(aliasName) == 0)
                Visit(aliasName);
        }

        void Visit(string current)
        {
            state[current] = 1;
            stack.Add(current);

            if (aliases.TryGetValue(current, out var target) && target?.Use is not null)
            {
                var next = target.Use;
                var nextState = state.GetValueOrDefault(next);
                if (nextState == 1)
                {
                    var cycleStart = stack.IndexOf(next);
                    var cycle = string.Join(" -> ", stack.Skip(cycleStart).Append(next));
                    throw new SubcoreException($"Circular alias reference detected in {sourceLabel}: {cycle}.");
                }

                if (nextState == 0 && aliases.ContainsKey(next))
                    Visit(next);
            }

            stack.RemoveAt(stack.Count - 1);
            state[current] = 2;
        }
    }

    private static string? ResolveAliasEffort(string aliasName, IReadOnlyDictionary<string, ModelTargetConfig> aliases)
    {
        var currentName = aliasName;
        while (aliases.TryGetValue(currentName, out var target))
        {
            if (target.Effort is not null)
                return target.Effort;

            if (target.Use is null)
                return null;

            currentName = target.Use;
        }

        return null;
    }

    private static void ValidateIdentifier(string? value, string kind, string sourceLabel)
    {
        if (string.IsNullOrEmpty(value) || !IdentifierRegex().IsMatch(value))
            throw new SubcoreException($"Invalid {kind} '{value}' in {sourceLabel}. Must match ^[a-z][a-z0-9_-]{{0,47}}$.");
    }

    private static void ValidateTargetShape(
        string context,
        string? use,
        string? provider,
        string? model,
        string? tier,
        string? effort)
    {
        var hasInlineTarget = provider is not null || model is not null || tier is not null;

        if (effort is not null && !AllowedEffortSet.Contains(effort))
            throw new SubcoreException($"Invalid effort '{effort}' in {context}. Allowed values: {string.Join(", ", AllowedEfforts)}.");

        if (use is not null)
        {
            if (!IdentifierRegex().IsMatch(use))
                throw new SubcoreException($"Invalid alias reference '{use}' in {context}. Must match ^[a-z][a-z0-9_-]{{0,47}}$.");

            if (hasInlineTarget)
                throw new SubcoreException($"Cannot mix 'use' with inline target fields (provider, model, tier) in {context}.");

            return;
        }

        if (provider is null && model is null && tier is null)
            throw new SubcoreException($"Empty target in {context}: specify 'use' or at least one of 'provider', 'model', or 'tier'.");

        if (provider is not null && !ProviderRegex().IsMatch(provider))
            throw new SubcoreException($"Invalid provider '{provider}' in {context}. Must be non-empty and match ^[a-zA-Z0-9][a-zA-Z0-9._-]{{0,47}}$.");

        if (model is not null && !ModelIdRegex().IsMatch(model))
            throw new SubcoreException($"Invalid model '{model}' in {context}. Must be 1-128 characters matching ^[a-zA-Z0-9](?:[a-zA-Z0-9._/:@+-]{{0,126}}[a-zA-Z0-9._/@+-])?$.");

        if (tier is not null && !AllowedTierSet.Contains(tier))
            throw new SubcoreException($"Invalid tier '{tier}' in {context}. Allowed values: {string.Join(", ", AllowedTiers)}.");
    }
}
