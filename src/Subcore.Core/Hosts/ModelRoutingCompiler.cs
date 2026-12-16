using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public static class ModelRoutingCompiler
{
    public const int MaxManagedBlockBytes = 3180;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static ResolvedModelsConfig Resolve(ModelsConfig? models) =>
        ModelRoutingResolver.Resolve(new SubcoreConfig { Models = models });

    public static string? ResolveClaudeModel(ResolvedRoleBinding role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return NativeTarget(role, IsClaudeCompatible) is { } target ? MapClaudeTarget(target) : null;
    }

    /// <summary>The thinking level for a Claude agent file, taken from the same target as its model.</summary>
    public static string? ResolveClaudeEffort(ResolvedRoleBinding role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return NativeTarget(role, IsClaudeCompatible)?.Effort?.Trim().ToLowerInvariant() switch
        {
            null or "" or "none" => null,
            "ultrathink" => "max",
            var effort => effort,
        };
    }

    /// <summary>
    /// What an agent file says when its role is set to another provider: the file can only hold a model
    /// of its own host, so without this the host would quietly run the role on the wrong model.
    /// </summary>
    public static string? DescribeOtherProviderTarget(ResolvedRoleBinding role, bool isAntigravity)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (role.Source == RoleBindingSource.Inherit || role.Target is null)
            return null;

        var isNative = isAntigravity ? IsAntigravityCompatible(role.Target) : IsClaudeCompatible(role.Target);
        return isNative
            ? null
            : $"The user set this role to run on {FormatTarget(role.Target)}: start it there with `delegate_task`, and use this agent only when that is unavailable.";
    }

    public static string? ResolveAntigravityModel(ResolvedRoleBinding role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return NativeTarget(role, IsAntigravityCompatible) is { } target ? MapAntigravityTarget(target) : null;
    }

    public static string? ResolveOpenCodeModel(ResolvedRoleBinding role)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (role.Source == RoleBindingSource.Inherit || role.Target is null)
            return null;

        return MapOpenCodeTarget(role.Target)
            ?? (role.Fallback is not null ? MapOpenCodeTarget(role.Fallback) : null);
    }

    public static string RenderT3RoleRoutingSection(ResolvedModelsConfig resolved) =>
        RenderT3RoleRoutingSection(resolved, maxSectionBytes: 1120);

    public static string RenderT3RoleRoutingSection(ResolvedModelsConfig resolved, int maxSectionBytes)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (!resolved.Enabled || maxSectionBytes <= 0)
            return string.Empty;

        var configured = resolved.Roles
            .Where(r => r.Source != RoleBindingSource.Inherit && r.Target is not null)
            .ToList();
        if (configured.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.Append('\n');
        sb.Append("## Role Routing\n");
        sb.Append('\n');
        sb.Append("Run each role on its target, never your own model or a generic agent: its native agent if the provider is yours, else `delegate_task` with the model and level (`thought_level` for Antigravity, `effort` for Claude/Codex). Fallback only if unavailable. `architect` is strictly read-only.\n");
        sb.Append('\n');
        sb.Append("| Role | Target | Fallback | Bounds |\n");
        sb.Append("| --- | --- | --- | --- |\n");

        var rowsAdded = 0;
        var truncatedCount = 0;
        for (var i = 0; i < configured.Count; i++)
        {
            var role = configured[i];
            var targetText = FormatTarget(role.Target!);
            var fallbackText = role.Fallback is not null ? FormatTarget(role.Fallback) : "-";
            var boundsText = role.ReadOnly ? "ro" : "rw";
            var row = $"| `{role.Role}` | {targetText} | {fallbackText} | {boundsText} |";

            var remaining = configured.Count - i - 1;
            var overflowSuffix = remaining > 0
                ? $"\n+{remaining} more roles; run `subcore_config(action=\"get\")`.\n"
                : string.Empty;

            var candidate = sb.ToString() + row + "\n" + overflowSuffix;
            if (Utf8NoBom.GetByteCount(candidate) > maxSectionBytes)
            {
                truncatedCount = configured.Count - i;
                break;
            }

            sb.Append(row).Append('\n');
            rowsAdded++;
        }

        if (rowsAdded == 0)
        {
            const string compactFallback = "\n## Role Routing\n\nConfigured via `config.json`; run `subcore_config(action=\"get\")` (`architect` is strictly read-only).\n";
            return Utf8NoBom.GetByteCount(compactFallback) <= maxSectionBytes
                ? compactFallback
                : string.Empty;
        }

        if (truncatedCount > 0)
        {
            sb.Append('\n');
            sb.Append($"+{truncatedCount} more roles; run `subcore_config(action=\"get\")`.\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// The role choices for the MCP server instructions, the one text every host gives its assistant.
    /// Returns an empty string when no role has a model, or when there is no room for even one.
    /// </summary>
    public static string RoutingSummary(ResolvedModelsConfig resolved, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (!resolved.Enabled)
            return string.Empty;

        var entries = resolved.Roles
            .Where(r => r.Source != RoleBindingSource.Inherit && r.Target is not null)
            .Select(r => r.Fallback is null
                ? $"`{r.Role}` {FormatTarget(r.Target!)}"
                : $"`{r.Role}` {FormatTarget(r.Target!)}, else {FormatTarget(r.Fallback)}")
            .ToList();
        if (entries.Count == 0)
            return string.Empty;

        const string intro = """
            Model routing: on. The user chose a model for each role. Give each part to the role that fits, on its set model and thinking level; never use a generic agent or your own model when a role fits.
            - Role on your own provider: start the native Subcore agent for that role.
            - Role on another provider: `delegate_task` with that provider, model, and thinking level (`thought_level` for Antigravity, `effort` for Claude/Codex).
            - Use the "else" model only when the first is unavailable, and say so. A mod's own `AGENTS.md` overrides this list.
            Roles:
            """;
        var text = intro.ReplaceLineEndings("\n") + " ";

        for (var shown = entries.Count; shown > 0; shown--)
        {
            var hidden = entries.Count - shown;
            var candidate = text + string.Join("; ", entries.Take(shown))
                + (hidden > 0 ? $"; +{hidden} more, run `subcore_config(action=\"get\")`." : ".");
            if (candidate.Length <= maxLength)
                return candidate;
        }

        return string.Empty;
    }

    public static string ComputeConfigFingerprint(ModelsConfig? models)
    {
        if (!HasManagedOutput(models))
            return "disabled";

        var parallel = ParallelWork.Resolve(models.Parallel);
        if (!models.Enabled)
            return $"parallel-{parallel.MaxAgents}";

        var resolved = Resolve(models);

        var normalized = new
        {
            enabled = resolved.Enabled,
            aliases = resolved.Aliases
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new
                {
                    name = kv.Key,
                    provider = kv.Value.Provider,
                    model = kv.Value.Model,
                    tier = kv.Value.Tier,
                    effort = kv.Value.Effort,
                }),
            roles = resolved.Roles
                .Where(r => r.Source != RoleBindingSource.Inherit)
                .OrderBy(r => r.Role, StringComparer.Ordinal)
                .Select(r => new
                {
                    role = r.Role,
                    readOnly = r.ReadOnly,
                    target = r.Target is null ? null : new
                    {
                        provider = r.Target.Provider,
                        model = r.Target.Model,
                        tier = r.Target.Tier,
                        effort = r.Target.Effort,
                    },
                    fallback = r.Fallback is null ? null : new
                    {
                        provider = r.Fallback.Provider,
                        model = r.Fallback.Model,
                        tier = r.Fallback.Tier,
                        effort = r.Fallback.Effort,
                    },
                }),
        };

        var json = JsonSerializer.Serialize(normalized);
        var hash = SHA256.HashData(Utf8NoBom.GetBytes(json));
        var fingerprint = Convert.ToHexStringLower(hash)[..16];
        return parallel.Enabled ? $"{fingerprint}-parallel-{parallel.MaxAgents}" : fingerprint;
    }

    /// <summary>Whether the models section changes anything in the installed host bundles.</summary>
    public static bool HasManagedOutput([NotNullWhen(true)] ModelsConfig? models) =>
        models is { Enabled: true } || models?.Parallel?.Enabled == true;

    private static ResolvedModelTarget? NativeTarget(ResolvedRoleBinding role, Func<ResolvedModelTarget, bool> isNative)
    {
        if (role.Source == RoleBindingSource.Inherit || role.Target is null)
            return null;

        if (isNative(role.Target))
            return role.Target;

        return role.Fallback is not null && isNative(role.Fallback) ? role.Fallback : null;
    }

    private static bool IsClaudeCompatible(ResolvedModelTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Provider))
            return string.Equals(T3CodeSettings.CanonicalProviderKey(target.Provider), "claude", StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(target.Model))
            return true;

        var model = target.Model.Trim();
        return string.Equals(model, "haiku", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "sonnet", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "opus", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "fable", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "inherit", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("anthropic/claude-", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAntigravityCompatible(ResolvedModelTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Provider))
            return string.Equals(T3CodeSettings.CanonicalProviderKey(target.Provider), "antigravity", StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(target.Model))
            return true;

        var model = target.Model.Trim();
        return string.Equals(model, "flash", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "flash_lite", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "pro", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model, "inherit", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("google/gemini-", StringComparison.OrdinalIgnoreCase);
    }

    private static string? MapClaudeTarget(ResolvedModelTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Model))
        {
            var model = target.Model.Trim();
            const string anthropicPrefix = "anthropic/";
            if (model.StartsWith(anthropicPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var stripped = model[anthropicPrefix.Length..].Trim();
                if (stripped.Length == 0 || !char.IsAsciiLetterOrDigit(stripped[0]))
                    return null;

                model = stripped;
            }

            if (model.Length == 0 || !char.IsAsciiLetterOrDigit(model[0]))
                return null;

            return string.Equals(model, "inherit", StringComparison.OrdinalIgnoreCase)
                ? null
                : model;
        }

        if (string.IsNullOrWhiteSpace(target.Tier))
            return null;

        return target.Tier.Trim().ToLowerInvariant() switch
        {
            "fast" => "haiku",
            "balanced" => "sonnet",
            "deep" => "opus",
            "inherit" => null,
            _ => null,
        };
    }

    private static string? MapAntigravityTarget(ResolvedModelTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Model))
        {
            var model = target.Model.Trim();
            const string googlePrefix = "google/";
            if (model.StartsWith(googlePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var stripped = model[googlePrefix.Length..].Trim();
                if (stripped.Length == 0 || !char.IsAsciiLetterOrDigit(stripped[0]))
                    return MapAntigravityTier(target.Tier);

                model = stripped;
            }

            var lower = model.ToLowerInvariant();
            if (lower is "inherit" or "flash_lite" or "flash" or "pro")
                return lower;

            var fromTier = MapAntigravityTier(target.Tier);
            if (fromTier is not null)
                return fromTier;

            if (lower.Contains("flash-lite", StringComparison.Ordinal) || lower.Contains("flash_lite", StringComparison.Ordinal))
                return "flash_lite";
            if (lower.Contains("flash", StringComparison.Ordinal) || lower.Contains("hydrogen", StringComparison.Ordinal))
                return "flash";
            if (lower.StartsWith("gemini-", StringComparison.Ordinal)
                || lower.EndsWith("-pro", StringComparison.Ordinal)
                || lower.Contains("-pro-", StringComparison.Ordinal))
            {
                return "pro";
            }

            return null;
        }

        return MapAntigravityTier(target.Tier);
    }

    private static string? MapAntigravityTier(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier))
            return null;

        return tier.Trim().ToLowerInvariant() switch
        {
            "fast" => "flash",
            "balanced" => "pro",
            "deep" => "pro",
            "inherit" => "inherit",
            _ => null,
        };
    }

    private static string? MapOpenCodeTarget(ResolvedModelTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Model)
            || string.Equals(target.Model, "inherit", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var model = target.Model.Trim();
        if (model.Contains('/', StringComparison.Ordinal))
            return model;

        if (string.IsNullOrWhiteSpace(target.Provider))
            return null;

        var canonical = T3CodeSettings.CanonicalProviderKey(target.Provider);
        var openCodeProvider = canonical switch
        {
            "claude" => "anthropic",
            "codex" => "openai",
            "antigravity" => "google",
            _ => canonical,
        };

        return string.IsNullOrEmpty(openCodeProvider) || openCodeProvider == "inherit"
            ? null
            : $"{openCodeProvider}/{model}";
    }

    private static string FormatTarget(ResolvedModelTarget target)
    {
        var provider = string.IsNullOrWhiteSpace(target.Provider)
            ? null
            : T3CodeSettings.CanonicalProviderKey(target.Provider);
        var modelOrTier = !string.IsNullOrWhiteSpace(target.Model)
            ? target.Model
            : !string.IsNullOrWhiteSpace(target.Tier)
                ? target.Tier
                : "inherit";

        var core = provider is not null ? $"{provider}/{modelOrTier}" : modelOrTier;
        return !string.IsNullOrWhiteSpace(target.Effort)
            ? $"{core} ({target.Effort})"
            : core;
    }
}
