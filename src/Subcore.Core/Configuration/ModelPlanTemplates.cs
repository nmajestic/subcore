using Subcore.Core.Hosts;

namespace Subcore.Core.Configuration;

public sealed record ModelPlanTemplateCompatibility(
    bool AllProvidersAvailable,
    IReadOnlyList<string> MissingProviders,
    string Badge);

/// <summary>A model choice in a template. Slots are named after the job, so any model can fill them.</summary>
public sealed record ModelPlanSlot(string Alias, string Label, ModelTargetConfig? Default);

public sealed record ModelPlanTemplate(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> RequiredProviders,
    IReadOnlyList<ModelPlanSlot> Slots,
    IReadOnlyDictionary<string, RoleBindingConfig> Roles)
{
    public ModelsConfig BuildConfig() => BuildConfig(new Dictionary<string, ModelTargetConfig?>());

    /// <summary>
    /// Builds the config with some slots refilled. A slot set to null means "use the session's own model":
    /// its alias is left out and the roles that rely on it inherit.
    /// </summary>
    public ModelsConfig BuildConfig(IReadOnlyDictionary<string, ModelTargetConfig?> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);

        var aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal);
        foreach (var slot in Slots)
        {
            if ((choices.TryGetValue(slot.Alias, out var choice) ? choice : slot.Default) is { } target)
                aliases[slot.Alias] = target;
        }

        var roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal);
        foreach (var (role, binding) in Roles)
        {
            if (binding.Use is null || !aliases.ContainsKey(binding.Use))
                continue;

            roles[role] = binding.Fallback?.Use is { } fallback && !aliases.ContainsKey(fallback)
                ? binding with { Fallback = null }
                : binding;
        }

        return new ModelsConfig { Enabled = true, Aliases = aliases, Roles = roles };
    }

    public IReadOnlyList<string> RolesUsing(string alias) =>
        [.. Roles.Where(r => string.Equals(r.Value.Use, alias, StringComparison.Ordinal)).Select(r => r.Key)];

    public IReadOnlyList<string> RolesFallingBackTo(string alias) =>
        [.. Roles.Where(r => string.Equals(r.Value.Fallback?.Use, alias, StringComparison.Ordinal)).Select(r => r.Key)];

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
    private static readonly IReadOnlyDictionary<string, RoleBindingConfig> ThreeTierRoles = Roles(
        ("architect", "deep", "xhigh", "balanced"),
        ("reviewer", "deep", "high", "balanced"),
        ("designer", "deep", "high", "balanced"),
        ("artist", "deep", "high", "balanced"),
        ("migrator", "deep", "high", "balanced"),
        ("implementer", "balanced", "high", "fast"),
        ("runner", "balanced", "medium", "fast"),
        ("triager", "balanced", "medium", "fast"),
        ("publisher", "balanced", "medium", "fast"),
        ("navigator", "fast", "low", null),
        ("researcher", "fast", "low", null));

    private static readonly IReadOnlyList<ModelPlanTemplate> Templates =
    [
        new(
            Id: "claude-antigravity",
            Name: "Claude + Antigravity",
            Description: "Claude and Gemini plans: Opus designs, Neon codes, Hydrogen looks up.",
            RequiredProviders: ["claude", "antigravity"],
            Slots:
            [
                Slot("deep", "Deep", "claude", "opus", "deep", "high"),
                Slot("code", "Code", "antigravity", "gemini-4-neon", "deep", "high"),
                Slot("fast", "Fast", "antigravity", "gemini-4-hydrogen", "fast", "low"),
                Slot("backup", "Backup", "claude", "sonnet", "balanced", "medium"),
                Slot("backup_fast", "Backup, fast", "claude", "haiku", "fast", "low"),
            ],
            // Backups come from the other plan, so a used-up plan does not stop the work. The reviewer is
            // the exception: its backup stays off the model that wrote the code.
            Roles: Roles(
                ("architect", "deep", "xhigh", "code"),
                ("reviewer", "deep", "high", "backup"),
                ("designer", "deep", "medium", "code"),
                ("artist", "deep", "high", "code"),
                ("migrator", "deep", "high", "code"),
                ("implementer", "code", "high", "backup"),
                ("triager", "code", "medium", "backup"),
                ("runner", "fast", "medium", "backup_fast"),
                ("publisher", "fast", "low", "backup_fast"),
                ("navigator", "fast", "low", "backup_fast"),
                ("researcher", "fast", "low", "backup_fast"))),
        new(
            Id: "claude-max-antigravity",
            Name: "Claude Max + Antigravity",
            Description: "Fable plans and reviews, Neon codes, Opus designs, Hydrogen looks up.",
            RequiredProviders: ["claude", "antigravity"],
            Slots:
            [
                Slot("deep", "Deep", "claude", "fable", "deep", "medium"),
                Slot("code", "Code", "antigravity", "gemini-4-neon", "deep", "high"),
                Slot("design", "Design", "claude", "opus", "deep", "high"),
                Slot("fast", "Fast", "antigravity", "gemini-4-hydrogen", "fast", "medium"),
                Slot("backup", "Backup", "claude", "sonnet", "balanced", "high"),
            ],
            // Every backup comes from the other plan. The reviewer never shares a model with the
            // implementer, even when both are on their backups.
            Roles: Roles(
                ("architect", "deep", "high", "code", "xhigh"),
                ("reviewer", "deep", "medium", "fast", "high"),
                ("implementer", "code", "high", "design", "high"),
                ("migrator", "code", "high", "design", "high"),
                ("triager", "code", "medium", "backup", "high"),
                ("designer", "design", "medium", "code", "high"),
                ("artist", "design", "high", "code", "high"),
                ("runner", "fast", "medium", "backup", "high"),
                ("publisher", "fast", "medium", "backup", "high"),
                ("navigator", "fast", "medium", "backup", "high"),
                ("researcher", "fast", "medium", "backup", "high"))),
        new(
            Id: "claude-pro",
            Name: "Claude Only (Pro)",
            Description: "Saves usage: Sonnet thinks and writes code, Haiku does the lookups.",
            RequiredProviders: ["claude"],
            Slots:
            [
                Slot("main", "Main", "claude", "sonnet", "balanced", "medium"),
                Slot("fast", "Fast", "claude", "haiku", "fast", "low"),
            ],
            Roles: Roles(
                ("architect", "main", "high", "fast"),
                ("reviewer", "main", "high", "fast"),
                ("implementer", "main", "medium", "fast"),
                ("designer", "main", "medium", "fast"),
                ("artist", "main", "medium", "fast"),
                ("migrator", "main", "medium", "fast"),
                ("navigator", "fast", "low", null),
                ("researcher", "fast", "low", null),
                ("triager", "fast", "low", null),
                ("runner", "fast", "low", null),
                ("publisher", "fast", "low", null))),
        new(
            Id: "claude-max",
            Name: "Claude Only (Max)",
            Description: "Quality first: Opus designs, reviews, and migrates; Sonnet writes the code.",
            RequiredProviders: ["claude"],
            Slots:
            [
                Slot("deep", "Deep", "claude", "opus", "deep", "high"),
                Slot("balanced", "Balanced", "claude", "sonnet", "balanced", "medium"),
                Slot("fast", "Fast", "claude", "haiku", "fast", "low"),
            ],
            Roles: ThreeTierRoles),
        new(
            Id: "antigravity-only",
            Name: "Antigravity Only",
            Description: "Neon for design, code, and review; Hydrogen for lookups and test runs.",
            RequiredProviders: ["antigravity"],
            Slots:
            [
                Slot("deep", "Deep", "antigravity", "gemini-4-neon", "deep", "high"),
                Slot("fast", "Fast", "antigravity", "gemini-4-hydrogen", "fast", "low"),
            ],
            Roles: Roles(
                ("architect", "deep", "xhigh", "fast"),
                ("reviewer", "deep", "xhigh", "fast"),
                ("implementer", "deep", "high", "fast"),
                ("designer", "deep", "high", "fast"),
                ("artist", "deep", "high", "fast"),
                ("triager", "deep", "medium", "fast"),
                ("migrator", "deep", "medium", "fast"),
                ("navigator", "fast", "low", null),
                ("researcher", "fast", "low", null),
                ("runner", "fast", "low", null),
                ("publisher", "fast", "low", null))),
        new(
            Id: "claude-codex",
            Name: "Claude + Codex",
            Description: "Claude designs and reviews; Codex writes, tests, and migrates the code.",
            RequiredProviders: ["claude", "codex"],
            Slots:
            [
                Slot("deep", "Deep", "claude", "opus", "deep", "high"),
                Slot("balanced", "Balanced", "claude", "sonnet", "balanced", "medium"),
                Slot("fast", "Fast", "claude", "haiku", "fast", "low"),
                Slot("code", "Code", "codex", "gpt-6.1-sol", "balanced", "medium"),
                Slot("code_fast", "Code, fast", "codex", "gpt-6-luna", "fast", "low"),
            ],
            Roles: Roles(
                ("architect", "deep", "xhigh", "code"),
                ("reviewer", "deep", "high", "code"),
                ("artist", "deep", "high", "balanced"),
                ("designer", "balanced", "high", "code"),
                ("publisher", "balanced", "low", "code_fast"),
                ("navigator", "fast", "low", "code_fast"),
                ("researcher", "fast", "low", "code_fast"),
                ("implementer", "code", "medium", "balanced"),
                ("migrator", "code", "high", "balanced"),
                ("runner", "code_fast", "low", "fast"),
                ("triager", "code_fast", "medium", "balanced"))),
        new(
            Id: "claude-codex-antigravity",
            Name: "Claude + Codex + Antigravity",
            Description: "One provider per job, each with a backup from another provider.",
            RequiredProviders: ["claude", "codex", "antigravity"],
            Slots:
            [
                Slot("deep", "Deep", "claude", "opus", "deep", "high"),
                Slot("code", "Code", "codex", "gpt-6.1-sol", "balanced", "medium"),
                Slot("design", "Design", "antigravity", "gemini-4-neon", "deep", "high"),
                Slot("fast", "Fast", "antigravity", "gemini-4-hydrogen", "fast", "low"),
            ],
            Roles: Roles(
                ("architect", "deep", "xhigh", "design"),
                ("reviewer", "deep", "high", "code"),
                ("implementer", "code", "medium", "fast"),
                ("migrator", "code", "high", "design"),
                ("runner", "code", "low", "fast"),
                ("artist", "design", "high", "deep"),
                ("designer", "design", "high", "deep"),
                ("navigator", "fast", "low", "code"),
                ("researcher", "fast", "low", "code"),
                ("triager", "fast", "medium", "code"),
                ("publisher", "fast", "low", "code"))),
        new(
            Id: "opencode-byok",
            Name: "OpenCode / BYOK",
            Description: "Your own API keys through OpenCode, as provider/model IDs.",
            RequiredProviders: ["opencode"],
            Slots:
            [
                Slot("deep", "Deep", "opencode", "anthropic/claude-opus-5-5", "deep", "high"),
                Slot("balanced", "Balanced", "opencode", "openai/gpt-6.1-sol", "balanced", "medium"),
                Slot("fast", "Fast", "opencode", "openai/gpt-6-luna", "fast", "low"),
            ],
            Roles: ThreeTierRoles),
        new(
            Id: "custom-blank",
            Name: "Custom",
            Description: "Pick your own model for each job. Jobs left on the session model inherit it.",
            RequiredProviders: [],
            Slots:
            [
                new("deep", "Deep", null),
                new("balanced", "Balanced", null),
                new("fast", "Fast", null),
            ],
            Roles: ThreeTierRoles),
    ];

    public static IReadOnlyList<ModelPlanTemplate> All => Templates;

    public static ModelPlanTemplate Default => Templates[0];

    /// <summary>The default template when its providers are here, otherwise the one that uses the most of them.</summary>
    public static ModelPlanTemplate Suggest(IReadOnlySet<string> availableProviders)
    {
        bool IsReady(ModelPlanTemplate template) => template.EvaluateCompatibility(availableProviders).AllProvidersAvailable;

        return IsReady(Default)
            ? Default
            : Templates.Where(IsReady).MaxBy(t => t.RequiredProviders.Count) ?? Default;
    }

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

    private static ModelPlanSlot Slot(string alias, string label, string provider, string model, string tier, string effort) =>
        new(alias, label, new ModelTargetConfig { Provider = provider, Model = model, Tier = tier, Effort = effort });

    private static Dictionary<string, RoleBindingConfig> Roles(
        params (string Role, string Use, string Effort, string? Fallback)[] plan) =>
        Roles([.. plan.Select(p => (p.Role, p.Use, p.Effort, p.Fallback, (string?)null))]);

    /// <summary>A null fallback effort keeps the effort of the fallback's own slot.</summary>
    private static Dictionary<string, RoleBindingConfig> Roles(
        params (string Role, string Use, string Effort, string? Fallback, string? FallbackEffort)[] plan) =>
        plan.ToDictionary(
            p => p.Role,
            p => new RoleBindingConfig
            {
                Use = p.Use,
                Effort = p.Effort,
                Fallback = p.Fallback is null ? null : new RoleFallbackConfig { Use = p.Fallback, Effort = p.FallbackEffort },
            },
            StringComparer.Ordinal);
}
