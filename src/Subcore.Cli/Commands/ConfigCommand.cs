using System.CommandLine;
using Subcore.Cli.Tui;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Hosts;
using Subcore.Core.Mods;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Commands;

internal static class ConfigCommand
{
    internal static Func<bool> IsInteractiveTty { get; set; } = DefaultIsInteractiveTty;

    internal static Func<ConfigTuiState, int>? RunTuiOverride { get; set; }

    private static bool DefaultIsInteractiveTty() => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    private static Option<string?> CreateModOption() => new("--mod")
    {
        Description = "Path to a mod directory or subcore.json file.",
        HelpName = "path",
        Recursive = true,
    };

    private static Option<bool> CreateSyncOption() => new("--sync")
    {
        Description = "Synchronize host bundles (global) or AGENTS.md (--mod) after saving.",
    };

    public static Command Create()
    {
        var modOpt = CreateModOption();
        var command = new Command(
            "config",
            "Open the interactive config TUI on a TTY, or show configuration summary when piped or with --json.");
        command.Options.Add(modOpt);
        command.SetAction(args => RunConfigRoot(args, modOpt));
        command.Subcommands.Add(CreateShow(modOpt));
        command.Subcommands.Add(CreateRoles(modOpt));
        command.Subcommands.Add(CreateParallel(modOpt));
        return command;
    }

    private static Command CreateParallel(Option<string?> modOpt)
    {
        var stateArg = new Argument<string?>("state")
        {
            Description = "on, off, or (with --mod) inherit. Leave out to show the current setting.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        stateArg.AcceptOnlyFromAmong("on", "off", "inherit");
        var maxOpt = new Option<int?>("--max")
        {
            Description = $"Most subagents to run at once ({ParallelWork.MinAgents}-{ParallelWork.MaxAgentsLimit}, default {ParallelWork.DefaultMaxAgents}).",
            HelpName = "count",
        };
        var syncOpt = CreateSyncOption();
        var command = new Command("parallel", "Tell assistants to always split work across subagents.")
        {
            stateArg,
            maxOpt,
            syncOpt,
        };
        command.SetAction(args => RunParallel(args, modOpt, syncOpt, stateArg, maxOpt));
        return command;
    }

    private static Command CreateShow(Option<string?> modOpt)
    {
        var command = new Command("show", "Show the folders Subcore uses and where each one comes from.");
        command.SetAction(args => RunShow(args, modOpt));
        return command;
    }

    private static Command CreateRoles(Option<string?> modOpt)
    {
        var roles = new Command("roles", "Inspect and configure role-based model routing.");
        roles.SetAction(args => RunRolesShow(args, modOpt));
        roles.Subcommands.Add(CreateRolesShow(modOpt));
        roles.Subcommands.Add(CreateRolesEnable(modOpt));
        roles.Subcommands.Add(CreateRolesDisable(modOpt));
        roles.Subcommands.Add(CreateRolesSet(modOpt));
        roles.Subcommands.Add(CreateRolesAlias(modOpt));
        roles.Subcommands.Add(CreateRolesReset(modOpt));
        return roles;
    }

    private static Command CreateRolesShow(Option<string?> modOpt)
    {
        var command = new Command("show", "Show resolved role-based model routing and aliases.");
        command.SetAction(args => RunRolesShow(args, modOpt));
        return command;
    }

    private static Command CreateRolesEnable(Option<string?> modOpt)
    {
        var syncOpt = CreateSyncOption();
        var command = new Command("enable", "Enable role-based model routing.");
        command.Options.Add(syncOpt);
        command.SetAction(args => RunRolesToggle(args, modOpt, syncOpt, enable: true));
        return command;
    }

    private static Command CreateRolesDisable(Option<string?> modOpt)
    {
        var syncOpt = CreateSyncOption();
        var command = new Command("disable", "Disable role-based model routing.");
        command.Options.Add(syncOpt);
        command.SetAction(args => RunRolesToggle(args, modOpt, syncOpt, enable: false));
        return command;
    }

    private static Command CreateRolesSet(Option<string?> modOpt)
    {
        var roleArg = new Argument<string>("role") { Description = "Role name to configure." };
        var useOpt = new Option<string?>("--use") { Description = "Alias name for the primary model target.", HelpName = "alias" };
        var providerOpt = new Option<string?>("--provider") { Description = "Provider name for the primary target.", HelpName = "provider" };
        var modelOpt = new Option<string?>("--model") { Description = "Model identifier for the primary target.", HelpName = "model" };
        var tierOpt = new Option<string?>("--tier") { Description = "Model tier (fast, balanced, deep, inherit).", HelpName = "tier" };
        var effortOpt = new Option<string?>("--effort") { Description = "Reasoning effort / thinking level (none, low, medium, high, xhigh, max, ultrathink).", HelpName = "effort" };
        effortOpt.Aliases.Add("--thinking");
        var clearEffortOpt = new Option<bool>("--clear-effort") { Description = "Clear any per-role effort/thinking override." };
        clearEffortOpt.Aliases.Add("--clear-thinking");
        var fallbackOpt = new Option<string?>("--fallback") { Description = "Alias name for the fallback model target.", HelpName = "alias" };
        var fallbackProviderOpt = new Option<string?>("--fallback-provider") { Description = "Provider name for the fallback target.", HelpName = "provider" };
        var fallbackModelOpt = new Option<string?>("--fallback-model") { Description = "Model identifier for the fallback target.", HelpName = "model" };
        var fallbackTierOpt = new Option<string?>("--fallback-tier") { Description = "Model tier for the fallback target.", HelpName = "tier" };
        var fallbackEffortOpt = new Option<string?>("--fallback-effort") { Description = "Reasoning effort / thinking level for the fallback target.", HelpName = "effort" };
        fallbackEffortOpt.Aliases.Add("--fallback-thinking");
        var clearFallbackOpt = new Option<bool>("--clear-fallback") { Description = "Clear any configured fallback target." };
        var readOnlyOpt = new Option<bool?>("--read-only") { Description = "Override read-only constraint (true or false).", HelpName = "bool" };
        var syncOpt = CreateSyncOption();

        var command = new Command("set", "Configure a role's model target, fallback, or read-only bound.")
        {
            roleArg,
            useOpt,
            providerOpt,
            modelOpt,
            tierOpt,
            effortOpt,
            clearEffortOpt,
            fallbackOpt,
            fallbackProviderOpt,
            fallbackModelOpt,
            fallbackTierOpt,
            fallbackEffortOpt,
            clearFallbackOpt,
            readOnlyOpt,
            syncOpt,
        };

        command.SetAction(args => RunRolesSet(
            args,
            modOpt,
            syncOpt,
            roleArg,
            useOpt,
            providerOpt,
            modelOpt,
            tierOpt,
            effortOpt,
            clearEffortOpt,
            fallbackOpt,
            fallbackProviderOpt,
            fallbackModelOpt,
            fallbackTierOpt,
            fallbackEffortOpt,
            clearFallbackOpt,
            readOnlyOpt));

        return command;
    }

    private static Command CreateRolesAlias(Option<string?> modOpt)
    {
        var nameArg = new Argument<string?>("name")
        {
            Description = "Alias name to list, add, update, or remove.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var useOpt = new Option<string?>("--use") { Description = "Target another alias name.", HelpName = "alias" };
        var providerOpt = new Option<string?>("--provider") { Description = "Provider name.", HelpName = "provider" };
        var modelOpt = new Option<string?>("--model") { Description = "Model identifier.", HelpName = "model" };
        var tierOpt = new Option<string?>("--tier") { Description = "Model tier (fast, balanced, deep, inherit).", HelpName = "tier" };
        var effortOpt = new Option<string?>("--effort") { Description = "Reasoning effort / thinking level (none, low, medium, high, xhigh, max, ultrathink).", HelpName = "effort" };
        effortOpt.Aliases.Add("--thinking");
        var removeOpt = new Option<bool>("--remove") { Description = "Remove the named alias." };
        var syncOpt = CreateSyncOption();

        var command = new Command("alias", "List, add, update, or remove model aliases.")
        {
            nameArg,
            useOpt,
            providerOpt,
            modelOpt,
            tierOpt,
            effortOpt,
            removeOpt,
            syncOpt,
        };

        command.SetAction(args => RunRolesAlias(
            args,
            modOpt,
            syncOpt,
            nameArg,
            useOpt,
            providerOpt,
            modelOpt,
            tierOpt,
            effortOpt,
            removeOpt));

        return command;
    }

    private static Command CreateRolesReset(Option<string?> modOpt)
    {
        var roleArg = new Argument<string?>("role")
        {
            Description = "Role name to reset to inherited defaults.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var allOpt = new Option<bool>("--all") { Description = "Reset all roles and aliases in the target config." };
        var syncOpt = CreateSyncOption();

        var command = new Command("reset", "Reset a role binding or all model routing configuration.")
        {
            roleArg,
            allOpt,
            syncOpt,
        };

        command.SetAction(args => RunRolesReset(args, modOpt, syncOpt, roleArg, allOpt));
        return command;
    }

    private static int RunConfigRoot(ParseResult args, Option<string?> modOpt)
    {
        var modTarget = ResolveModTarget(args.GetValue(modOpt));

        if (!GlobalOptions.WantsJson(args) && IsInteractiveTty())
        {
            var host = HostEnvironment.Current;
            var globalPath = SubcoreConfig.FilePath(host);
            var global = SubcoreConfig.Load(globalPath);
            var state = modTarget is null
                ? ConfigTuiState.CreateGlobal(host, globalPath, global)
                : ConfigTuiState.CreateMod(
                    host,
                    globalPath,
                    global,
                    modTarget.ModDir,
                    modTarget.ConfigPath,
                    ModConfig.Load(modTarget.ConfigPath));

            return RunTuiOverride?.Invoke(state) ?? ConfigTuiApp.RunInteractive(state);
        }

        return modTarget is not null
            ? RunModShow(args, modTarget)
            : RunShow(args, modOpt);
    }

    private static int RunModShow(ParseResult args, ModTarget modTarget)
    {
        var host = HostEnvironment.Current;
        var globalPath = SubcoreConfig.FilePath(host);
        var global = SubcoreConfig.Load(globalPath);
        var mod = ModConfig.Load(modTarget.ConfigPath);
        var exists = File.Exists(modTarget.ConfigPath);
        var resolved = ModelRoutingResolver.Resolve(global, mod);

        var configuredRoles = mod.Models?.Roles.Count ?? 0;
        var modelsStatus = resolved.Enabled
            ? $"enabled ({configuredRoles} {(configuredRoles == 1 ? "role" : "roles")} overridden)"
            : "disabled (opt-in)";

        List<string> lines =
        [
            Line("mod", modTarget.ModDir),
            Line("config", exists ? modTarget.ConfigPath : $"{modTarget.ConfigPath} (not created, using defaults)"),
            Line("folder", mod.Folder ?? "(auto)"),
            Line("solution", mod.Solution ?? "(auto)"),
            Line("profile", mod.TestProfile ?? "(default)"),
            Line("models", modelsStatus),
            DescribeParallel(resolved.Parallel),
        ];

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                Mod = new { Path = modTarget.ModDir },
                Config = new { Path = modTarget.ConfigPath, Exists = exists },
                mod.Folder,
                mod.Solution,
                mod.DocsSlug,
                mod.TestProfile,
                mod.ExtraFiles,
                Models = new
                {
                    Enabled = resolved.Enabled,
                    ConfiguredAliases = mod.Models?.Aliases.Count ?? 0,
                    ConfiguredRoles = configuredRoles,
                    resolved.Parallel,
                },
            });
    }

    private static int RunShow(ParseResult args, Option<string?> modOpt)
    {
        var modTarget = ResolveModTarget(args.GetValue(modOpt));
        if (modTarget is not null)
            return RunModShow(args, modTarget);

        var paths = GlobalOptions.Paths(args);
        var file = SubcoreConfig.FilePath(HostEnvironment.Current);
        var exists = File.Exists(file);

        // Show every folder even when one fails, so one run lists everything there is to fix.
        var problems = new List<string>();
        var game = Try(paths.GameDir);
        var install = game is null ? null : Try(() => GameInstall.Read(game.Path));
        var mods = Try(paths.ModsDir);
        var projects = Try(paths.ProjectsDir);
        var models = Try(GlobalOptions.Config)?.Models;

        List<string> lines = [Line("config", exists ? file : $"{file} (not created, using defaults)"), Line("game", Describe(game))];
        if (install is not null)
        {
            lines.Add(Line("version", install.SteamBuild is null ? install.Version : $"{install.Version} (Steam build {install.SteamBuild})"));
            lines.AddRange(install.Warnings.Select(warning => $"warning: {warning}"));
        }

        lines.Add(Line("mods", Describe(mods)));
        lines.Add(Line("projects", Describe(projects)));

        var configuredRoles = models?.Roles.Count ?? 0;
        var modelsStatus = models is { Enabled: true }
            ? $"enabled ({configuredRoles} {(configuredRoles == 1 ? "role" : "roles")} configured)"
            : "disabled (opt-in)";
        lines.Add(Line("models", modelsStatus));
        var parallel = ParallelWork.Resolve(models?.Parallel);
        lines.Add(DescribeParallel(parallel));

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                Config = new { Path = file, Exists = exists },
                Game = game,
                install?.Version,
                install?.SteamBuild,
                Mods = mods,
                Projects = projects,
                Warnings = install?.Warnings ?? [],
                Models = new
                {
                    Enabled = models?.Enabled ?? false,
                    ConfiguredAliases = models?.Aliases.Count ?? 0,
                    ConfiguredRoles = configuredRoles,
                    Parallel = parallel,
                },
            },
            problems.Count == 0 ? ExitCodes.Success : ExitCodes.Failure,
            problems.Count == 0 ? null : string.Join('\n', problems.Distinct()));

        T? Try<T>(Func<T> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                problems.Add(e.Message);
                return null;
            }
        }
    }

    private static int RunRolesShow(ParseResult args, Option<string?> modOpt)
    {
        var host = HostEnvironment.Current;
        var modTarget = ResolveModTarget(args.GetValue(modOpt));
        var globalPath = SubcoreConfig.FilePath(host);
        var global = SubcoreConfig.Load(globalPath);
        var mod = modTarget is null ? null : ModConfig.Load(modTarget.ConfigPath);
        var resolved = ModelRoutingResolver.Resolve(global, mod);

        var scope = modTarget is null ? "global" : "mod";
        var configPath = modTarget?.ConfigPath ?? globalPath;

        var lines = new List<string>
        {
            $"scope: {(modTarget is null ? "global" : $"mod ({modTarget.ModDir})")}",
            $"config: {configPath}",
            $"enabled: {(resolved.Enabled ? "true" : "false")}",
            string.Empty,
            "aliases:",
        };

        if (resolved.Aliases.Count == 0)
        {
            lines.Add("  (none)");
        }
        else
        {
            foreach (var (name, target) in resolved.Aliases.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                lines.Add($"  {name,-16} {FormatTarget(target with { AliasName = null })}");
        }

        lines.Add(string.Empty);
        lines.Add("roles:");
        lines.Add($"  {"role",-14} {"source",-8} {"bounds",-13} {"target",-32} fallback");
        foreach (var role in resolved.Roles)
        {
            var bounds = role.ReadOnly ? "[read-only]" : "[read-write]";
            var source = role.Source.ToString().ToLowerInvariant();
            var target = FormatTarget(role.Target);
            var fallback = role.Fallback is null ? "-" : FormatTarget(role.Fallback);
            lines.Add($"  {role.Role,-14} {source,-8} {bounds,-13} {target,-32} {fallback}");
        }

        var payload = new
        {
            Scope = scope,
            ConfigPath = configPath,
            resolved.Enabled,
            Aliases = resolved.Aliases
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            Roles = resolved.Roles.Select(r => new
            {
                r.Role,
                r.IsBuiltIn,
                r.ReadOnly,
                Source = r.Source.ToString().ToLowerInvariant(),
                r.Target,
                r.Fallback,
            }),
        };

        return Reporter.For(args).Finish(string.Join('\n', lines), payload);
    }

    private static int RunParallel(
        ParseResult args,
        Option<string?> modOpt,
        Option<bool> syncOpt,
        Argument<string?> stateArg,
        Option<int?> maxOpt)
    {
        var host = HostEnvironment.Current;
        var modTarget = ResolveModTarget(args.GetValue(modOpt));
        var requested = args.GetValue(stateArg);
        var max = args.GetValue(maxOpt);
        if (requested == "inherit" && modTarget is null)
            throw new SubcoreException("'inherit' only works with --mod; use on or off for the global setting.");
        if (requested == "inherit" && max is not null)
            throw new SubcoreException("Cannot combine 'inherit' with --max.");

        // Asking for a limit means wanting the feature, so --max alone also switches it on.
        ParallelConfig? Apply(ParallelConfig? current) => requested switch
        {
            "inherit" => null,
            null when max is null => current,
            _ => new ParallelConfig { Enabled = requested != "off", MaxAgents = max ?? current?.MaxAgents },
        };

        var state = MutateModels(
            host,
            modTarget,
            global => Apply(global.Parallel) is var next && next != global.Parallel
                ? (global with { Parallel = next }, true)
                : (global, false),
            mod => Apply(mod.Parallel) is var next && next != mod.Parallel
                ? ((mod with { Parallel = next }).NullIfEmpty(), true)
                : (mod, false));
        var sync = RunSync(host, args.GetValue(syncOpt), state.Global, modTarget);

        var restartRequired = modTarget is null && state.Changed;

        var lines = new List<string> { $"{DescribeParallel(state.Resolved.Parallel)} in {state.Scope} config ({state.ConfigPath})" };
        if (sync.Text is not null)
            lines.Add(sync.Text);
        else if (state.Changed)
        {
            lines.Add(modTarget is null
                ? "Pass --sync, or run `subcore install`, so your assistants pick it up."
                : "Pass --sync, or run `subcore agents sync`, so your assistants pick it up.");
        }

        if (restartRequired)
            lines.Add(RestartHint);

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                state.Scope,
                state.ConfigPath,
                state.Resolved.Parallel,
                state.Changed,
                RestartRequired = restartRequired,
                Sync = sync.Json,
            });
    }

    // Assistants read the global setting from the MCP server once, when it starts.
    private const string RestartHint = "Restart any assistants already running so they pick up the change.";

    private static string DescribeParallel(ResolvedParallelWork parallel) =>
        parallel.Enabled ? $"parallel work: on, up to {parallel.MaxAgents} subagents" : "parallel work: off";

    private static int RunRolesToggle(ParseResult args, Option<string?> modOpt, Option<bool> syncOpt, bool enable)
    {
        var host = HostEnvironment.Current;
        var modTarget = ResolveModTarget(args.GetValue(modOpt));
        var syncRequested = args.GetValue(syncOpt);

        var state = MutateModels(
            host,
            modTarget,
            global =>
            {
                var changed = global.Enabled != enable;
                return (global with { Enabled = enable }, changed);
            },
            mod =>
            {
                var changed = mod.Enabled != enable;
                return (mod with { Enabled = enable }, changed);
            });

        var sync = RunSync(host, syncRequested, state.Global, modTarget);

        var lines = new List<string>
        {
            $"Model routing {(enable ? "enabled" : "disabled")} in {state.Scope} config ({state.ConfigPath}).",
        };
        if (sync.Text is not null)
            lines.Add(sync.Text);
        if (modTarget is null && state.Changed)
            lines.Add(RestartHint);

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                state.Scope,
                state.ConfigPath,
                Enabled = enable,
                state.Changed,
                Sync = sync.Json,
            });
    }

    private static int RunRolesSet(
        ParseResult args,
        Option<string?> modOpt,
        Option<bool> syncOpt,
        Argument<string> roleArg,
        Option<string?> useOpt,
        Option<string?> providerOpt,
        Option<string?> modelOpt,
        Option<string?> tierOpt,
        Option<string?> effortOpt,
        Option<bool> clearEffortOpt,
        Option<string?> fallbackOpt,
        Option<string?> fallbackProviderOpt,
        Option<string?> fallbackModelOpt,
        Option<string?> fallbackTierOpt,
        Option<string?> fallbackEffortOpt,
        Option<bool> clearFallbackOpt,
        Option<bool?> readOnlyOpt)
    {
        var roleName = args.GetValue(roleArg)!;
        var use = args.GetValue(useOpt);
        var provider = args.GetValue(providerOpt);
        var model = args.GetValue(modelOpt);
        var tier = args.GetValue(tierOpt);
        var effort = args.GetValue(effortOpt);
        var clearEffort = args.GetValue(clearEffortOpt);
        var fallbackUse = args.GetValue(fallbackOpt);
        var fallbackProvider = args.GetValue(fallbackProviderOpt);
        var fallbackModel = args.GetValue(fallbackModelOpt);
        var fallbackTier = args.GetValue(fallbackTierOpt);
        var fallbackEffort = args.GetValue(fallbackEffortOpt);
        var clearFallback = args.GetValue(clearFallbackOpt);
        var readOnly = args.GetValue(readOnlyOpt);
        var syncRequested = args.GetValue(syncOpt);

        if (clearEffort && effort is not null)
            throw new SubcoreException("Cannot mix '--clear-effort' with '--effort'.");

        var hasUse = use is not null;
        var hasInlineTarget = provider is not null || model is not null || tier is not null;
        if (hasUse && hasInlineTarget)
            throw new SubcoreException("Cannot mix '--use' with inline target options (--provider, --model, --tier).");

        var hasFallbackUse = fallbackUse is not null;
        var hasInlineFallback = fallbackProvider is not null || fallbackModel is not null || fallbackTier is not null;
        if (clearFallback && (hasFallbackUse || hasInlineFallback || fallbackEffort is not null))
            throw new SubcoreException("Cannot mix '--clear-fallback' with fallback options.");
        if (hasFallbackUse && hasInlineFallback)
            throw new SubcoreException("Cannot mix '--fallback' with inline fallback options (--fallback-provider, --fallback-model, --fallback-tier).");

        var host = HostEnvironment.Current;
        var modTarget = ResolveModTarget(args.GetValue(modOpt));

        RoleBindingConfig BuildUpdatedBinding(IReadOnlyDictionary<string, RoleBindingConfig> existingRoles)
        {
            existingRoles.TryGetValue(roleName, out var existing);

            string? nextUse;
            string? nextProvider;
            string? nextModel;
            string? nextTier;
            string? nextEffort;

            if (hasUse || hasInlineTarget)
            {
                nextUse = use;
                nextProvider = provider;
                nextModel = model;
                nextTier = tier;
                nextEffort = clearEffort ? null : effort;
            }
            else if (existing is not null && (effort is not null || clearEffort || clearFallback || hasFallbackUse || hasInlineFallback || fallbackEffort is not null || readOnly.HasValue))
            {
                nextUse = existing.Use;
                nextProvider = existing.Provider;
                nextModel = existing.Model;
                nextTier = existing.Tier;
                nextEffort = clearEffort ? null : (effort ?? existing.Effort);
            }
            else
            {
                nextUse = null;
                nextProvider = null;
                nextModel = null;
                nextTier = null;
                nextEffort = effort;
            }

            RoleFallbackConfig? nextFallback;
            if (clearFallback)
            {
                nextFallback = null;
            }
            else if (hasFallbackUse || hasInlineFallback)
            {
                nextFallback = new RoleFallbackConfig
                {
                    Use = fallbackUse,
                    Provider = fallbackProvider,
                    Model = fallbackModel,
                    Tier = fallbackTier,
                    Effort = fallbackEffort,
                };
            }
            else if (fallbackEffort is not null && existing?.Fallback is not null)
            {
                nextFallback = existing.Fallback with { Effort = fallbackEffort };
            }
            else if (fallbackEffort is not null)
            {
                nextFallback = new RoleFallbackConfig { Effort = fallbackEffort };
            }
            else
            {
                nextFallback = existing?.Fallback;
            }

            return new RoleBindingConfig
            {
                Use = nextUse,
                Provider = nextProvider,
                Model = nextModel,
                Tier = nextTier,
                Effort = nextEffort,
                Fallback = nextFallback,
                ReadOnly = readOnly ?? existing?.ReadOnly,
            };
        }

        var state = MutateModels(
            host,
            modTarget,
            global =>
            {
                var roles = new Dictionary<string, RoleBindingConfig>(global.Roles, StringComparer.Ordinal);
                var updated = BuildUpdatedBinding(roles);
                roles[roleName] = updated;
                return (global with { Roles = roles }, true);
            },
            mod =>
            {
                var roles = new Dictionary<string, RoleBindingConfig>(mod.Roles, StringComparer.Ordinal);
                var updated = BuildUpdatedBinding(roles);
                roles[roleName] = updated;
                return (mod with { Roles = roles }, true);
            });

        var resolvedRole = state.Resolved.GetRole(roleName)!;
        var sync = RunSync(host, syncRequested, state.Global, modTarget);

        var lines = new List<string>
        {
            $"Role '{roleName}' updated in {state.Scope} config ({state.ConfigPath}): {FormatTarget(resolvedRole.Target)}"
            + (resolvedRole.Fallback is null ? string.Empty : $" (fallback: {FormatTarget(resolvedRole.Fallback)})"),
        };
        if (sync.Text is not null)
            lines.Add(sync.Text);
        if (modTarget is null && state.Changed)
            lines.Add(RestartHint);

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                state.Scope,
                state.ConfigPath,
                Role = new
                {
                    resolvedRole.Role,
                    resolvedRole.IsBuiltIn,
                    resolvedRole.ReadOnly,
                    Source = resolvedRole.Source.ToString().ToLowerInvariant(),
                    resolvedRole.Target,
                    resolvedRole.Fallback,
                },
                Sync = sync.Json,
            });
    }

    private static int RunRolesAlias(
        ParseResult args,
        Option<string?> modOpt,
        Option<bool> syncOpt,
        Argument<string?> nameArg,
        Option<string?> useOpt,
        Option<string?> providerOpt,
        Option<string?> modelOpt,
        Option<string?> tierOpt,
        Option<string?> effortOpt,
        Option<bool> removeOpt)
    {
        var name = args.GetValue(nameArg);
        var use = args.GetValue(useOpt);
        var provider = args.GetValue(providerOpt);
        var model = args.GetValue(modelOpt);
        var tier = args.GetValue(tierOpt);
        var effort = args.GetValue(effortOpt);
        var remove = args.GetValue(removeOpt);
        var syncRequested = args.GetValue(syncOpt);

        var hasTargetFlags = use is not null || provider is not null || model is not null || tier is not null || effort is not null;

        var host = HostEnvironment.Current;
        var modTarget = ResolveModTarget(args.GetValue(modOpt));

        if (string.IsNullOrWhiteSpace(name))
        {
            if (remove || hasTargetFlags)
                throw new SubcoreException("Alias <name> is required when adding, updating, or removing an alias.");

            var globalPath = SubcoreConfig.FilePath(host);
            var global = SubcoreConfig.Load(globalPath);
            var mod = modTarget is null ? null : ModConfig.Load(modTarget.ConfigPath);
            var resolved = ModelRoutingResolver.Resolve(global, mod);

            var scope = modTarget is null ? "global" : "mod";
            var configPath = modTarget?.ConfigPath ?? globalPath;

            var listLines = new List<string> { $"aliases ({scope}):" };
            if (resolved.Aliases.Count == 0)
            {
                listLines.Add("  (none)");
            }
            else
            {
                foreach (var (aliasName, target) in resolved.Aliases.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    listLines.Add($"  {aliasName,-16} {FormatTarget(target with { AliasName = null })}");
            }

            return Reporter.For(args).Finish(
                string.Join('\n', listLines),
                new
                {
                    Scope = scope,
                    ConfigPath = configPath,
                    Aliases = resolved.Aliases
                        .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                });
        }

        if (remove && hasTargetFlags)
            throw new SubcoreException("Cannot mix '--remove' with target options (--use, --provider, --model, --tier, --effort).");

        var state = MutateModels(
            host,
            modTarget,
            global =>
            {
                var aliases = new Dictionary<string, ModelTargetConfig>(global.Aliases, StringComparer.Ordinal);
                if (remove)
                {
                    if (!aliases.Remove(name))
                        throw new SubcoreException($"Alias '{name}' is not defined in global config.");
                    return (global with { Aliases = aliases }, true);
                }

                aliases[name] = new ModelTargetConfig
                {
                    Use = use,
                    Provider = provider,
                    Model = model,
                    Tier = tier,
                    Effort = effort,
                };
                return (global with { Aliases = aliases }, true);
            },
            mod =>
            {
                var aliases = new Dictionary<string, ModelTargetConfig>(mod.Aliases, StringComparer.Ordinal);
                if (remove)
                {
                    if (!aliases.Remove(name))
                        throw new SubcoreException($"Alias '{name}' is not defined in mod config.");
                    return (mod with { Aliases = aliases }, true);
                }

                aliases[name] = new ModelTargetConfig
                {
                    Use = use,
                    Provider = provider,
                    Model = model,
                    Tier = tier,
                    Effort = effort,
                };
                return (mod with { Aliases = aliases }, true);
            });

        var sync = RunSync(host, syncRequested, state.Global, modTarget);

        ResolvedModelTarget? resolvedAlias = remove ? null : state.Resolved.Aliases[name];
        var lines = new List<string>
        {
            remove
                ? $"Alias '{name}' removed from {state.Scope} config ({state.ConfigPath})."
                : $"Alias '{name}' saved in {state.Scope} config ({state.ConfigPath}): {FormatTarget(resolvedAlias! with { AliasName = null })}",
        };
        if (sync.Text is not null)
            lines.Add(sync.Text);
        if (modTarget is null && state.Changed)
            lines.Add(RestartHint);

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                state.Scope,
                state.ConfigPath,
                Alias = name,
                Removed = remove,
                Target = resolvedAlias,
                Sync = sync.Json,
            });
    }

    private static int RunRolesReset(ParseResult args, Option<string?> modOpt, Option<bool> syncOpt, Argument<string?> roleArg, Option<bool> allOpt)
    {
        var role = args.GetValue(roleArg);
        var all = args.GetValue(allOpt);
        var syncRequested = args.GetValue(syncOpt);

        if (all && !string.IsNullOrWhiteSpace(role))
            throw new SubcoreException("Cannot specify both <role> and --all.");
        if (!all && string.IsNullOrWhiteSpace(role))
            throw new SubcoreException("Specify a <role> to reset or pass --all to reset all role and alias configuration.");

        var host = HostEnvironment.Current;
        var modTarget = ResolveModTarget(args.GetValue(modOpt));

        var state = MutateModels(
            host,
            modTarget,
            global =>
            {
                // Parallel work is its own setting, so resetting the routing leaves it alone.
                if (all)
                {
                    return global.Parallel is null
                        ? (null, true)
                        : (new ModelsConfig { Parallel = global.Parallel }, global.Enabled || global.Aliases.Count + global.Roles.Count > 0);
                }

                var roles = new Dictionary<string, RoleBindingConfig>(global.Roles, StringComparer.Ordinal);
                var changed = roles.Remove(role!);
                return (global with { Roles = roles }, changed);
            },
            mod =>
            {
                if (all)
                {
                    return mod.Parallel is null
                        ? (null, true)
                        : (new ModModelsConfig { Parallel = mod.Parallel }, mod.Enabled is not null || mod.Aliases.Count + mod.Roles.Count > 0);
                }

                var roles = new Dictionary<string, RoleBindingConfig>(mod.Roles, StringComparer.Ordinal);
                var changed = roles.Remove(role!);
                return (mod with { Roles = roles }, changed);
            },
            hadExistingModels: (global, mod) => modTarget is null ? global.Models is not null : mod!.Models is not null);

        var sync = RunSync(host, syncRequested, state.Global, modTarget);

        string message;
        if (all)
        {
            message = state.Changed
                ? $"Reset all model routing configuration in {state.Scope} config ({state.ConfigPath})."
                : $"No model routing configuration to reset in {state.Scope} config ({state.ConfigPath}).";
        }
        else
        {
            message = state.Changed
                ? $"Reset role '{role}' in {state.Scope} config ({state.ConfigPath})."
                : $"Role '{role}' was not configured in {state.Scope} config ({state.ConfigPath}).";
        }

        var lines = new List<string> { message };
        if (sync.Text is not null)
            lines.Add(sync.Text);
        if (modTarget is null && state.Changed)
            lines.Add(RestartHint);

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                state.Scope,
                state.ConfigPath,
                Role = role,
                All = all,
                state.Changed,
                Sync = sync.Json,
            });
    }

    private sealed record ModTarget(string ModDir, string ConfigPath);

    private sealed record MutatedState(
        string Scope,
        string ConfigPath,
        SubcoreConfig Global,
        ModConfig? Mod,
        ResolvedModelsConfig Resolved,
        bool Changed);

    private sealed record SyncResult(string? Text, object? Json);

    private static ModTarget? ResolveModTarget(string? modPath)
    {
        if (string.IsNullOrWhiteSpace(modPath))
            return null;

        var full = Path.GetFullPath(modPath);
        string modConfigPath;
        string modDir;
        var fileNameComparison = HostEnvironment.Current.IsWindows
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(Path.GetFileName(full), ModConfig.FileName, fileNameComparison))
        {
            modConfigPath = full;
            modDir = Path.GetDirectoryName(modConfigPath)
                ?? throw new SubcoreException($"Could not determine mod directory for '{modPath}'.");
        }
        else if (File.Exists(full))
        {
            throw new SubcoreException($"Path '{modPath}' is a file, not a mod directory or '{ModConfig.FileName}'.");
        }
        else
        {
            modDir = full;
            modConfigPath = Path.Combine(modDir, ModConfig.FileName);
        }

        if (!Directory.Exists(modDir))
            throw new SubcoreException($"Mod directory does not exist: {modDir}");

        return new ModTarget(modDir, modConfigPath);
    }

    private static MutatedState MutateModels(
        HostEnvironment host,
        ModTarget? modTarget,
        Func<ModelsConfig, (ModelsConfig? Next, bool Changed)> updateGlobal,
        Func<ModModelsConfig, (ModModelsConfig? Next, bool Changed)> updateMod,
        Func<SubcoreConfig, ModConfig?, bool>? hadExistingModels = null)
    {
        var globalPath = SubcoreConfig.FilePath(host);
        var global = SubcoreConfig.Load(globalPath);

        if (modTarget is null)
        {
            var (nextModels, changed) = updateGlobal(global.Models ?? new ModelsConfig());
            if (hadExistingModels is not null && !hadExistingModels(global, null))
                changed = false;

            var updatedGlobal = global with { Models = nextModels };
            var resolved = ModelRoutingResolver.Resolve(updatedGlobal);
            if (changed)
                updatedGlobal.Save(globalPath);

            return new MutatedState("global", globalPath, updatedGlobal, null, resolved, changed);
        }
        else
        {
            var mod = ModConfig.Load(modTarget.ConfigPath);
            var (nextModModels, changed) = updateMod(mod.Models ?? new ModModelsConfig());
            if (hadExistingModels is not null && !hadExistingModels(global, mod))
                changed = false;

            var updatedMod = mod with { Models = nextModModels };
            var resolved = ModelRoutingResolver.Resolve(global, updatedMod);
            if (changed)
                updatedMod.Save(modTarget.ConfigPath);

            return new MutatedState("mod", modTarget.ConfigPath, global, updatedMod, resolved, changed);
        }
    }

    private static SyncResult RunSync(HostEnvironment host, bool syncRequested, SubcoreConfig global, ModTarget? modTarget)
    {
        if (!syncRequested)
            return new SyncResult(null, null);

        if (modTarget is not null)
        {
            var aboutXml = Path.Combine(modTarget.ModDir, "About", "About.xml");
            if (!File.Exists(aboutXml))
            {
                return new SyncResult(
                    $"sync: skipped (no About/About.xml in {modTarget.ModDir})",
                    new
                    {
                        Performed = false,
                        Scope = "mod",
                        Skipped = true,
                        Reason = $"No About/About.xml found in {modTarget.ModDir}.",
                    });
            }

            var agentsPath = Path.Combine(modTarget.ModDir, "AGENTS.md");
            var detectedMode = AgentsFileGenerator.DetectExistingMode(agentsPath);
            var result = AgentsFileGenerator.Sync(new AgentsRequest(
                modTarget.ModDir,
                Mode: detectedMode,
                Shims: [],
                GlobalModels: global.Models));
            if (!result.Ok)
                throw new SubcoreException(result.Error ?? $"Failed to sync AGENTS.md in {modTarget.ModDir}.");

            var statusText = result.Status switch
            {
                AgentsCheckStatus.UpToDate => "up_to_date",
                AgentsCheckStatus.Drifted => "drifted",
                AgentsCheckStatus.Missing => "missing",
                _ => "unknown",
            };
            var syncLines = new List<string> { $"sync: AGENTS.md {statusText} ({result.AgentsPath})" };
            syncLines.AddRange(result.Warnings.Select(warning => $"warning: {warning}"));
            return new SyncResult(
                string.Join('\n', syncLines),
                new
                {
                    Performed = true,
                    Scope = "mod",
                    result.Ok,
                    Status = statusText,
                    result.Changed,
                    result.AgentsPath,
                    result.Warnings,
                });
        }

        var mcp = McpServerLocator.Resolve(host, global);
        var hosts = HostInstaller.InstallAll(host, global, mcp);
        var installed = hosts.Count(h => h.Status == InstallStatus.Installed);
        var upToDate = hosts.Count(h => h.Status == InstallStatus.UpToDate);
        var skipped = hosts.Count(h => h.Status == InstallStatus.Skipped);
        var manual = hosts.Count(h => h.Status == InstallStatus.Manual);

        return new SyncResult(
            $"sync: {installed} installed, {upToDate} up to date, {skipped} skipped" + (manual > 0 ? $", {manual} manual" : string.Empty),
            new
            {
                Performed = true,
                Scope = "global",
                Installed = installed,
                UpToDate = upToDate,
                Skipped = skipped,
                Manual = manual,
                Hosts = hosts.Select(h => new
                {
                    h.Id,
                    Status = h.Status switch
                    {
                        InstallStatus.Installed => "installed",
                        InstallStatus.UpToDate => "up_to_date",
                        InstallStatus.Skipped => "skipped",
                        InstallStatus.Manual => "manual",
                        _ => h.Status.ToString().ToLowerInvariant(),
                    },
                    h.Path,
                }),
            });
    }

    private static string FormatTarget(ResolvedModelTarget? target)
    {
        if (target is null)
            return "(inherit)";

        var parts = new List<string>();
        if (target.Provider is not null && target.Model is not null)
            parts.Add($"{target.Provider}/{target.Model}");
        else if (target.Provider is not null)
            parts.Add(target.Provider);
        else if (target.Model is not null)
            parts.Add(target.Model);

        if (target.Tier is not null)
            parts.Add($"tier={target.Tier}");
        if (target.Effort is not null)
            parts.Add($"effort={target.Effort}");

        var detail = string.Join(", ", parts);
        return target.AliasName is not null
            ? $"@{target.AliasName} ({detail})"
            : detail;
    }

    private static string Describe(ResolvedPath? path) => path is null ? "not found" : $"{path.Path} ({path.Source})";

    private static string Line(string name, string value) => $"{name,-9}{value}";
}
