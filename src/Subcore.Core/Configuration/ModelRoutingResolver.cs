using Subcore.Core.Mods;

namespace Subcore.Core.Configuration;

public enum RoleBindingSource
{
    Inherit,
    Global,
    Mod,
}

public sealed record ResolvedModelTarget(
    string? Provider,
    string? Model,
    string? Tier,
    string? Effort,
    string? AliasName = null);

public sealed record ResolvedRoleBinding(
    string Role,
    bool IsBuiltIn,
    bool ReadOnly,
    RoleBindingSource Source,
    ResolvedModelTarget? Target,
    ResolvedModelTarget? Fallback);

public sealed record ResolvedModelsConfig(
    bool Enabled,
    bool HasGlobalConfig,
    bool HasModOverride,
    IReadOnlyDictionary<string, ResolvedModelTarget> Aliases,
    IReadOnlyList<ResolvedRoleBinding> Roles)
{
    public bool HasAnyModRoleOverrides { get; init; }

    public ResolvedParallelWork Parallel { get; init; } = ParallelWork.Resolve(null);

    public ResolvedRoleBinding? GetRole(string name) =>
        Roles.FirstOrDefault(r => string.Equals(r.Role, name, StringComparison.Ordinal));
}

public static class ModelRoutingResolver
{
    public static ResolvedModelsConfig Resolve(SubcoreConfig global, ModConfig? mod = null)
    {
        ArgumentNullException.ThrowIfNull(global);

        ModelRoutingValidator.ValidateGlobal(global);
        if (mod is not null)
            ModelRoutingValidator.ValidateMod(mod);

        var mergedAliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal);
        if (global.Models is not null)
        {
            foreach (var (name, target) in global.Models.Aliases)
                mergedAliases[name] = target;
        }

        if (mod?.Models is not null)
        {
            foreach (var (name, target) in mod.Models.Aliases)
                mergedAliases[name] = target;
        }

        ModelRoutingValidator.ValidateAliasCycles(mergedAliases, "merged global + mod configuration");

        var modAliasNames = mod?.Models is not null
            ? new HashSet<string>(mod.Models.Aliases.Keys, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var modInfluencedAliases = new HashSet<string>(StringComparer.Ordinal);
        var resolvedAliases = ResolveAliases(mergedAliases, modAliasNames, modInfluencedAliases);
        var enabled = mod?.Models?.Enabled ?? global.Models?.Enabled ?? false;

        var customRoles = new SortedSet<string>(StringComparer.Ordinal);
        CollectCustomRoles(global.Models?.Roles, customRoles);
        CollectCustomRoles(mod?.Models?.Roles, customRoles);

        var resolvedRoles = new List<ResolvedRoleBinding>(BuiltInRoles.All.Count + customRoles.Count);
        foreach (var builtIn in BuiltInRoles.All)
        {
            resolvedRoles.Add(ResolveRole(builtIn.Name, builtIn, global.Models?.Roles, mod?.Models?.Roles, resolvedAliases, modInfluencedAliases));
        }

        foreach (var customRole in customRoles)
        {
            resolvedRoles.Add(ResolveRole(customRole, builtIn: null, global.Models?.Roles, mod?.Models?.Roles, resolvedAliases, modInfluencedAliases));
        }

        var hasAnyModOverride = mod?.Models is { } modModels
            && (modModels.Enabled.HasValue || modModels.Aliases.Count > 0 || modModels.Roles.Count > 0);

        return new ResolvedModelsConfig(
            Enabled: enabled,
            HasGlobalConfig: global.Models is not null,
            HasModOverride: mod?.Models is not null,
            Aliases: resolvedAliases,
            Roles: resolvedRoles)
        {
            HasAnyModRoleOverrides = hasAnyModOverride,
            Parallel = ParallelWork.Resolve(global.Models?.Parallel, mod?.Models?.Parallel),
        };
    }

    private static Dictionary<string, ResolvedModelTarget> ResolveAliases(
        IReadOnlyDictionary<string, ModelTargetConfig> mergedAliases,
        IReadOnlySet<string> modAliasNames,
        HashSet<string> modInfluencedAliases)
    {
        var resolved = new Dictionary<string, ResolvedModelTarget>(StringComparer.Ordinal);
        foreach (var aliasName in mergedAliases.Keys)
        {
            ResolveAlias(aliasName, mergedAliases, resolved, modAliasNames, modInfluencedAliases);
        }

        return resolved;
    }

    private static ResolvedModelTarget ResolveAlias(
        string aliasName,
        IReadOnlyDictionary<string, ModelTargetConfig> mergedAliases,
        Dictionary<string, ResolvedModelTarget> resolved,
        IReadOnlySet<string> modAliasNames,
        HashSet<string> modInfluencedAliases)
    {
        if (resolved.TryGetValue(aliasName, out var existing))
            return existing;

        if (!mergedAliases.TryGetValue(aliasName, out var target))
            throw new SubcoreException($"Alias reference '{aliasName}' does not exist in configured aliases.");

        var isModInfluenced = modAliasNames.Contains(aliasName);

        ResolvedModelTarget result;
        if (target.Use is not null)
        {
            if (!mergedAliases.ContainsKey(target.Use))
                throw new SubcoreException($"Alias '{aliasName}' references unknown alias '{target.Use}'.");

            var inner = ResolveAlias(target.Use, mergedAliases, resolved, modAliasNames, modInfluencedAliases);
            if (modInfluencedAliases.Contains(target.Use))
                isModInfluenced = true;

            result = inner with { AliasName = aliasName, Effort = target.Effort ?? inner.Effort };
        }
        else
        {
            result = new ResolvedModelTarget(
                Provider: target.Provider,
                Model: target.Model,
                Tier: target.Tier,
                Effort: target.Effort,
                AliasName: aliasName);
        }

        if (isModInfluenced)
            modInfluencedAliases.Add(aliasName);

        resolved[aliasName] = result;
        return result;
    }

    private static void CollectCustomRoles(IReadOnlyDictionary<string, RoleBindingConfig>? roles, SortedSet<string> customRoles)
    {
        if (roles is null)
            return;

        foreach (var roleName in roles.Keys)
        {
            if (!BuiltInRoles.IsBuiltIn(roleName))
                customRoles.Add(roleName);
        }
    }

    private static ResolvedRoleBinding ResolveRole(
        string roleName,
        RoleDefinition? builtIn,
        IReadOnlyDictionary<string, RoleBindingConfig>? globalRoles,
        IReadOnlyDictionary<string, RoleBindingConfig>? modRoles,
        IReadOnlyDictionary<string, ResolvedModelTarget> resolvedAliases,
        IReadOnlySet<string> modInfluencedAliases)
    {
        RoleBindingConfig? binding = null;
        var source = RoleBindingSource.Inherit;

        if (modRoles is not null && modRoles.TryGetValue(roleName, out var modBinding))
        {
            binding = modBinding;
            source = RoleBindingSource.Mod;
        }
        else if (globalRoles is not null && globalRoles.TryGetValue(roleName, out var globalBinding))
        {
            binding = globalBinding;
            source = (binding.Use is not null && modInfluencedAliases.Contains(binding.Use))
                || (binding.Fallback?.Use is not null && modInfluencedAliases.Contains(binding.Fallback.Use))
                ? RoleBindingSource.Mod
                : RoleBindingSource.Global;
        }

        var readOnly = builtIn?.EnforceReadOnly == true
            ? true
            : binding?.ReadOnly ?? builtIn?.DefaultReadOnly ?? false;

        if (binding is null)
        {
            return new ResolvedRoleBinding(
                Role: roleName,
                IsBuiltIn: builtIn is not null,
                ReadOnly: readOnly,
                Source: source,
                Target: null,
                Fallback: null);
        }

        var target = binding.Use is not null
            ? WithEffortOverride(ResolveAliasRef(binding.Use, $"role '{roleName}'", resolvedAliases), binding.Effort)
            : new ResolvedModelTarget(binding.Provider, binding.Model, binding.Tier, binding.Effort);

        ResolvedModelTarget? fallback = null;
        if (binding.Fallback is not null)
        {
            fallback = binding.Fallback.Use is not null
                ? WithEffortOverride(ResolveAliasRef(binding.Fallback.Use, $"fallback for role '{roleName}'", resolvedAliases), binding.Fallback.Effort)
                : new ResolvedModelTarget(binding.Fallback.Provider, binding.Fallback.Model, binding.Fallback.Tier, binding.Fallback.Effort);
        }

        if (binding.Use is not null
            && binding.Fallback?.Use is not null
            && string.Equals(binding.Use, binding.Fallback.Use, StringComparison.Ordinal)
            && string.Equals(target.Effort, fallback?.Effort, StringComparison.Ordinal))
        {
            throw new SubcoreException(
                $"Role '{roleName}' cannot use the same alias '{binding.Use}' with the same effective effort '{target.Effort ?? "(default)"}' for both its primary target and its fallback.");
        }

        return new ResolvedRoleBinding(
            Role: roleName,
            IsBuiltIn: builtIn is not null,
            ReadOnly: readOnly,
            Source: source,
            Target: target,
            Fallback: fallback);
    }

    private static ResolvedModelTarget ResolveAliasRef(
        string aliasName,
        string context,
        IReadOnlyDictionary<string, ResolvedModelTarget> resolvedAliases)
    {
        if (!resolvedAliases.TryGetValue(aliasName, out var target))
            throw new SubcoreException($"{context} references unknown alias '{aliasName}'.");

        return target;
    }

    private static ResolvedModelTarget WithEffortOverride(ResolvedModelTarget target, string? effort) =>
        effort is not null ? target with { Effort = effort } : target;
}
