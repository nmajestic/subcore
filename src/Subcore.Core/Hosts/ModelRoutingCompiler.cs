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
        if (role.Source == RoleBindingSource.Inherit || role.Target is null)
            return null;

        if (IsClaudeCompatible(role.Target))
            return MapClaudeTarget(role.Target);

        if (role.Fallback is not null && IsClaudeCompatible(role.Fallback))
            return MapClaudeTarget(role.Fallback);

        return null;
    }

    public static string? ResolveAntigravityModel(ResolvedRoleBinding role)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (role.Source == RoleBindingSource.Inherit || role.Target is null)
            return null;

        if (IsAntigravityCompatible(role.Target))
            return MapAntigravityTarget(role.Target);

        if (role.Fallback is not null && IsAntigravityCompatible(role.Fallback))
            return MapAntigravityTarget(role.Fallback);

        return null;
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

    internal static string RenderT3RoleRoutingSection(ResolvedModelsConfig resolved, int maxSectionBytes)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (!resolved.Enabled)
            return string.Empty;

        var configured = resolved.Roles
            .Where(r => r.Source != RoleBindingSource.Inherit && r.Target is not null)
            .ToList();
        if (configured.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("## Role Routing");
        sb.AppendLine();
        sb.AppendLine("Delegate via `delegate_task` using each role's target, thinking level (`thought_level` for Antigravity, `effort` for Claude/Codex), and fallback; `architect` is strictly read-only and never writes production code.");
        sb.AppendLine();
        sb.AppendLine("| Role | Target | Fallback | Bounds |");
        sb.AppendLine("| --- | --- | --- | --- |");

        var truncatedCount = 0;
        for (var i = 0; i < configured.Count; i++)
        {
            var role = configured[i];
            var targetText = FormatTarget(role.Target!);
            var fallbackText = role.Fallback is not null ? FormatTarget(role.Fallback) : "-";
            var boundsText = role.ReadOnly ? "ro" : "rw";
            var row = $"| `{role.Role}` | {targetText} | {fallbackText} | {boundsText} |";

            var remaining = configured.Count - i - 1;
            var overflowLine = remaining > 0
                ? $"\n+{remaining} more roles; run `subcore_config(action=\"get\")`."
                : string.Empty;

            var candidate = sb.ToString() + row + "\n" + overflowLine;
            if (Utf8NoBom.GetByteCount(candidate) > maxSectionBytes)
            {
                truncatedCount = configured.Count - i;
                break;
            }

            sb.AppendLine(row);
        }

        if (truncatedCount > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"+{truncatedCount} more roles; run `subcore_config(action=\"get\")`.");
        }

        return sb.ToString().TrimEnd('\n') + "\n";
    }

    public static string ComputeConfigFingerprint(ModelsConfig? models)
    {
        if (models is null || !models.Enabled)
            return "disabled";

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
        return Convert.ToHexStringLower(hash)[..16];
    }

    private static bool IsClaudeCompatible(ResolvedModelTarget target) =>
        string.IsNullOrWhiteSpace(target.Provider)
        || string.Equals(T3CodeSettings.CanonicalProviderKey(target.Provider), "claude", StringComparison.Ordinal);

    private static bool IsAntigravityCompatible(ResolvedModelTarget target) =>
        string.IsNullOrWhiteSpace(target.Provider)
        || string.Equals(T3CodeSettings.CanonicalProviderKey(target.Provider), "antigravity", StringComparison.Ordinal);

    private static string? MapClaudeTarget(ResolvedModelTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Model))
        {
            return string.Equals(target.Model, "inherit", StringComparison.OrdinalIgnoreCase)
                ? null
                : target.Model;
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
            return target.Model;

        if (string.IsNullOrWhiteSpace(target.Tier))
            return null;

        return target.Tier.Trim().ToLowerInvariant() switch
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
