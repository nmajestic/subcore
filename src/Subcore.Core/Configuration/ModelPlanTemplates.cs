using Subcore.Core.Hosts;

namespace Subcore.Core.Configuration;

public sealed record ModelPlanTemplateCompatibility(
    bool AllProvidersAvailable,
    IReadOnlyList<string> MissingProviders,
    string Badge);

public sealed record ModelPlanTemplate(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> RequiredProviders,
    Func<ModelsConfig> BuildConfig)
{
    public ModelPlanTemplateCompatibility EvaluateCompatibility(IReadOnlySet<string> availableProviders)
    {
        ArgumentNullException.ThrowIfNull(availableProviders);

        if (RequiredProviders.Count == 0)
            return new ModelPlanTemplateCompatibility(true, [], "[any host]");

        var missing = new List<string>();
        foreach (var provider in RequiredProviders)
        {
            var canonical = T3CodeSettings.CanonicalProviderKey(provider);
            if (string.IsNullOrEmpty(canonical) || !availableProviders.Contains(canonical))
                missing.Add(string.IsNullOrEmpty(canonical) ? provider : canonical);
        }

        return missing.Count == 0
            ? new ModelPlanTemplateCompatibility(true, [], "[recommended — providers detected]")
            : new ModelPlanTemplateCompatibility(false, missing, $"[missing: {string.Join(", ", missing)}]");
    }
}

public static class ModelPlanTemplates
{
    private static readonly IReadOnlyList<ModelPlanTemplate> Templates =
    [
        new(
            Id: "claude-pro",
            Name: "Claude Only (Pro)",
            Description: "Budget-conscious Claude Pro setup using Sonnet for reasoning/coding and Haiku for fast lookups.",
            RequiredProviders: ["claude"],
            BuildConfig: BuildClaudePro),
        new(
            Id: "claude-max",
            Name: "Claude Only (Max)",
            Description: "Quality-first Claude Max setup using Opus for design/review/migration with Sonnet and Haiku fallbacks.",
            RequiredProviders: ["claude"],
            BuildConfig: BuildClaudeMax),
        new(
            Id: "antigravity-only",
            Name: "Antigravity Only",
            Description: "Antigravity setup sharing Neon and Hydrogen aliases with per-role thinking effort overrides.",
            RequiredProviders: ["antigravity"],
            BuildConfig: BuildAntigravityOnly),
        new(
            Id: "claude-codex",
            Name: "Claude + Codex",
            Description: "Pairs Claude for architecture, review, design, and research with Codex for implementation, testing, and migration.",
            RequiredProviders: ["claude", "codex"],
            BuildConfig: BuildClaudeCodex),
        new(
            Id: "claude-codex-antigravity",
            Name: "Claude + Codex + Antigravity",
            Description: "Full multi-provider T3 Code setup combining Claude, Codex, and Antigravity with cross-provider fallbacks.",
            RequiredProviders: ["claude", "codex", "antigravity"],
            BuildConfig: BuildClaudeCodexAntigravity),
        new(
            Id: "opencode-byok",
            Name: "OpenCode / BYOK",
            Description: "OpenCode provider/model routing with deep, balanced, and fast aliases and fallbacks.",
            RequiredProviders: ["opencode"],
            BuildConfig: BuildOpenCodeByok),
        new(
            Id: "custom-blank",
            Name: "Custom (Blank / Inherit All)",
            Description: "Enables role routing with empty aliases and roles so every helper inherits the active session model.",
            RequiredProviders: [],
            BuildConfig: static () => new ModelsConfig { Enabled = true }),
    ];

    public static IReadOnlyList<ModelPlanTemplate> All => Templates;

    public static ModelPlanTemplate? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        foreach (var template in Templates)
        {
            if (string.Equals(template.Id, id, StringComparison.OrdinalIgnoreCase))
                return template;
        }

        return null;
    }

    private static ModelsConfig BuildClaudePro() => new()
    {
        Enabled = true,
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["sonnet"] = new() { Provider = "claude", Model = "sonnet", Tier = "balanced", Effort = "medium" },
            ["haiku"] = new() { Provider = "claude", Model = "haiku", Tier = "fast", Effort = "low" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["architect"] = new() { Use = "sonnet", Effort = "high", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["reviewer"] = new() { Use = "sonnet", Effort = "high", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["implementer"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["designer"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["artist"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["migrator"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["navigator"] = new() { Use = "haiku", Effort = "low" },
            ["researcher"] = new() { Use = "haiku", Effort = "low" },
            ["triager"] = new() { Use = "haiku", Effort = "low" },
            ["runner"] = new() { Use = "haiku", Effort = "low" },
            ["publisher"] = new() { Use = "haiku", Effort = "low" },
        },
    };

    private static ModelsConfig BuildClaudeMax() => new()
    {
        Enabled = true,
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["opus"] = new() { Provider = "claude", Model = "opus", Tier = "deep", Effort = "high" },
            ["sonnet"] = new() { Provider = "claude", Model = "sonnet", Tier = "balanced", Effort = "medium" },
            ["haiku"] = new() { Provider = "claude", Model = "haiku", Tier = "fast", Effort = "low" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["architect"] = new() { Use = "opus", Effort = "xhigh", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["reviewer"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["designer"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["artist"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["migrator"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["implementer"] = new() { Use = "sonnet", Effort = "high", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["runner"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["triager"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["publisher"] = new() { Use = "sonnet", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["navigator"] = new() { Use = "haiku", Effort = "low" },
            ["researcher"] = new() { Use = "haiku", Effort = "low" },
        },
    };

    private static ModelsConfig BuildAntigravityOnly() => new()
    {
        Enabled = true,
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep", Effort = "high" },
            ["hydrogen"] = new() { Provider = "antigravity", Model = "gemini-4-hydrogen", Tier = "fast", Effort = "low" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["architect"] = new() { Use = "neon", Effort = "xhigh", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["reviewer"] = new() { Use = "neon", Effort = "xhigh", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["implementer"] = new() { Use = "neon", Effort = "high", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["designer"] = new() { Use = "neon", Effort = "high", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["artist"] = new() { Use = "neon", Effort = "high", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["triager"] = new() { Use = "neon", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["migrator"] = new() { Use = "neon", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["navigator"] = new() { Use = "hydrogen", Effort = "low" },
            ["researcher"] = new() { Use = "hydrogen", Effort = "low" },
            ["runner"] = new() { Use = "hydrogen", Effort = "low" },
            ["publisher"] = new() { Use = "hydrogen", Effort = "low" },
        },
    };

    private static ModelsConfig BuildClaudeCodex() => new()
    {
        Enabled = true,
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["opus"] = new() { Provider = "claude", Model = "opus", Tier = "deep", Effort = "high" },
            ["sonnet"] = new() { Provider = "claude", Model = "sonnet", Tier = "balanced", Effort = "medium" },
            ["haiku"] = new() { Provider = "claude", Model = "haiku", Tier = "fast", Effort = "low" },
            ["codex_main"] = new() { Provider = "codex", Model = "gpt-5.4", Tier = "deep", Effort = "medium" },
            ["codex_fast"] = new() { Provider = "codex", Model = "gpt-5-mini", Tier = "fast", Effort = "low" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["architect"] = new() { Use = "opus", Effort = "xhigh", Fallback = new RoleFallbackConfig { Use = "codex_main", Effort = "high" } },
            ["reviewer"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "codex_main", Effort = "high" } },
            ["designer"] = new() { Use = "sonnet", Effort = "high", Fallback = new RoleFallbackConfig { Use = "codex_main" } },
            ["artist"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["researcher"] = new() { Use = "haiku", Effort = "low", Fallback = new RoleFallbackConfig { Use = "codex_fast" } },
            ["navigator"] = new() { Use = "haiku", Effort = "low", Fallback = new RoleFallbackConfig { Use = "codex_fast" } },
            ["implementer"] = new() { Use = "codex_main", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["runner"] = new() { Use = "codex_fast", Effort = "low", Fallback = new RoleFallbackConfig { Use = "haiku" } },
            ["migrator"] = new() { Use = "codex_main", Effort = "high", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["triager"] = new() { Use = "codex_fast", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "sonnet" } },
            ["publisher"] = new() { Use = "sonnet", Effort = "low", Fallback = new RoleFallbackConfig { Use = "codex_fast" } },
        },
    };

    private static ModelsConfig BuildClaudeCodexAntigravity() => new()
    {
        Enabled = true,
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["opus"] = new() { Provider = "claude", Model = "opus", Tier = "deep", Effort = "high" },
            ["codex_main"] = new() { Provider = "codex", Model = "gpt-5.4", Tier = "deep", Effort = "medium" },
            ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep", Effort = "high" },
            ["hydrogen"] = new() { Provider = "antigravity", Model = "gemini-4-hydrogen", Tier = "fast", Effort = "low" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["architect"] = new() { Use = "opus", Effort = "xhigh", Fallback = new RoleFallbackConfig { Use = "neon" } },
            ["reviewer"] = new() { Use = "opus", Effort = "high", Fallback = new RoleFallbackConfig { Use = "codex_main", Effort = "high" } },
            ["implementer"] = new() { Use = "codex_main", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "hydrogen", Effort = "medium" } },
            ["migrator"] = new() { Use = "codex_main", Effort = "high", Fallback = new RoleFallbackConfig { Use = "neon" } },
            ["runner"] = new() { Use = "codex_main", Effort = "low", Fallback = new RoleFallbackConfig { Use = "hydrogen" } },
            ["artist"] = new() { Use = "neon", Effort = "high", Fallback = new RoleFallbackConfig { Use = "opus" } },
            ["designer"] = new() { Use = "neon", Effort = "high", Fallback = new RoleFallbackConfig { Use = "opus" } },
            ["navigator"] = new() { Use = "hydrogen", Effort = "low", Fallback = new RoleFallbackConfig { Use = "codex_main" } },
            ["researcher"] = new() { Use = "hydrogen", Effort = "low", Fallback = new RoleFallbackConfig { Use = "codex_main" } },
            ["triager"] = new() { Use = "hydrogen", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "codex_main" } },
            ["publisher"] = new() { Use = "hydrogen", Effort = "low", Fallback = new RoleFallbackConfig { Use = "codex_main" } },
        },
    };

    private static ModelsConfig BuildOpenCodeByok() => new()
    {
        Enabled = true,
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["deep"] = new() { Provider = "opencode", Model = "anthropic/claude-opus-4-6", Tier = "deep", Effort = "high" },
            ["balanced"] = new() { Provider = "opencode", Model = "openai/gpt-5.4", Tier = "balanced", Effort = "medium" },
            ["fast"] = new() { Provider = "opencode", Model = "openrouter/google/gemini-2.5-flash", Tier = "fast", Effort = "low" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["architect"] = new() { Use = "deep", Effort = "xhigh", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["reviewer"] = new() { Use = "deep", Effort = "high", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["designer"] = new() { Use = "deep", Effort = "high", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["artist"] = new() { Use = "deep", Effort = "high", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["implementer"] = new() { Use = "balanced", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "fast" } },
            ["migrator"] = new() { Use = "balanced", Effort = "high", Fallback = new RoleFallbackConfig { Use = "deep" } },
            ["runner"] = new() { Use = "balanced", Effort = "low", Fallback = new RoleFallbackConfig { Use = "fast" } },
            ["navigator"] = new() { Use = "fast", Effort = "low", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["researcher"] = new() { Use = "fast", Effort = "low", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["triager"] = new() { Use = "fast", Effort = "medium", Fallback = new RoleFallbackConfig { Use = "balanced" } },
            ["publisher"] = new() { Use = "fast", Effort = "low", Fallback = new RoleFallbackConfig { Use = "balanced" } },
        },
    };
}
