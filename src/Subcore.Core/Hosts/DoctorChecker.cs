using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;
using Subcore.Core.Mods;
using Subcore.Core.Scaffold;
using Subcore.Link;

namespace Subcore.Core.Hosts;

public sealed record DoctorProbes(
    Func<McpServerCommand, McpProbeResult>? ProbeMcp = null,
    Func<string, IReadOnlyList<string>, (bool Found, int ExitCode, string Output)>? RunCommand = null,
    Func<bool>? HasVulkanLoader = null,
    IReadOnlyList<string>? VulkanIcdDirs = null);

public static class DoctorChecker
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(5);

    public static DoctorReport Run(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        SystemPaths? system = null,
        DoctorProbes? probes = null)
    {
        var sys = system ?? SystemPaths.For(host);
        var probeMcp = probes?.ProbeMcp ?? (cmd => McpStartupProbe.Probe(cmd));
        var runCommand = probes?.RunCommand ?? DefaultRunCommand;
        var hasVulkanLoader = probes?.HasVulkanLoader ?? DefaultHasVulkanLoader;
        var vulkanIcdDirs = probes?.VulkanIcdDirs ?? (host.IsWindows
            ? []
            : [
                "/usr/share/vulkan/icd.d",
                "/etc/vulkan/icd.d",
                Path.Combine(host.Home, ".local", "share", "vulkan", "icd.d"),
            ]);

        var detected = HostDetector.DetectAll(host, config, sys);
        McpServerCommand? expectedMcp = null;
        try
        {
            expectedMcp = McpServerLocator.Resolve(host, config, system: sys);
        }
        catch (SubcoreException)
        {
        }

        var hostCheckConfig = ConfigForHostCheck(config);

        var hosts = CheckHosts(host, hostCheckConfig, detected, expectedMcp, probeMcp);
        var paths = CheckPaths(host, config, overrides);
        var prerequisites = CheckPrerequisites(host, runCommand, hasVulkanLoader, vulkanIcdDirs);
        var link = CheckLink(host, config, overrides);
        var modelRouting = CheckModelRouting(host, config, overrides, detected, expectedMcp);

        return new DoctorReport(hosts, paths, prerequisites, link, modelRouting);
    }

    internal static SubcoreConfig ConfigForHostCheck(SubcoreConfig config)
    {
        if (config.Models is not { Enabled: true })
            return config;

        try
        {
            _ = ModelRoutingResolver.Resolve(config);
            return config;
        }
        catch (SubcoreException)
        {
            return config with { Models = config.Models with { Enabled = false } };
        }
    }

    public static IReadOnlyList<HostDoctorItem> CheckHosts(
        HostEnvironment host,
        SubcoreConfig config,
        IReadOnlyList<DetectedHost> detected,
        McpServerCommand? expectedMcp,
        Func<McpServerCommand, McpProbeResult> probeMcp,
        bool skipMcpProbe = false)
    {
        var t3Detected = detected.FirstOrDefault(h => h.Kind == HostKind.T3Code && h.Found);
        var t3Server = t3Detected is not null
            ? T3CodeSettings.TryReadServer(t3Detected.TargetPath)
            : default;
        var t3HasSubcoreMcp = t3Detected is not null &&
            t3Server.Command is not null &&
            !t3Server.Disabled;
        var pathComparison = host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string? t3OwnedCodexAgentsMd = null;
        if (t3Detected is not null)
        {
            var t3BaseDir = T3CodeSettings.ResolveBaseDir(host, t3Detected.TargetPath);
            var (_, _, codexProvider) = T3CodeBundleSync.DetectActiveT3Providers(host, t3BaseDir, t3Detected.TargetPath);
            codexProvider |= detected.Any(h => h.Found && h.Kind == HostKind.CodexCli);
            if (codexProvider)
                t3OwnedCodexAgentsMd = Path.GetFullPath(Path.Combine(host.Home, ".codex", "AGENTS.md"));
        }

        var probeCache = new Dictionary<string, McpProbeResult>(StringComparer.Ordinal);
        var items = new List<HostDoctorItem>(detected.Count);

        foreach (var item in detected)
        {
            if (!item.Found)
            {
                items.Add(new HostDoctorItem(
                    item.Id,
                    item.DisplayName,
                    Found: false,
                    item.InstallMethod,
                    CheckStatus.NotFound,
                    Registered: false,
                    UpToDate: false,
                    McpOk: null,
                    Path: null,
                    Detail: "not found",
                    Fix: null));
                continue;
            }

            var t3OwnsCodexAgentsMd = false;
            if (item.Kind == HostKind.CodexCli && t3OwnedCodexAgentsMd is not null)
            {
                var codexDir = Path.GetDirectoryName(item.TargetPath);
                if (!string.IsNullOrEmpty(codexDir))
                {
                    var agentsMdPath = Path.GetFullPath(Path.Combine(codexDir, "AGENTS.md"));
                    t3OwnsCodexAgentsMd = string.Equals(agentsMdPath, t3OwnedCodexAgentsMd, pathComparison);
                }
            }

            var method = FormatMethod(item.InstallMethod);
            var (registered, upToDate, registeredCmd, disabled) = InspectHost(
                host,
                item,
                expectedMcp,
                t3HasSubcoreMcp,
                t3Server.Command,
                config.Models,
                t3OwnsCodexAgentsMd);
            var t3Info = item.Kind == HostKind.T3Code
                ? t3Server
                : default;
            T3BundleCheckResult? t3BundleCheck = null;
            if (item.Kind == HostKind.T3Code && registered && !string.IsNullOrWhiteSpace(item.SecondaryTargetPath))
            {
                var t3BaseDir = T3CodeSettings.ResolveBaseDir(host, item.TargetPath);
                var (agProvider, claudeProvider, codexProvider) =
                    T3CodeBundleSync.DetectActiveT3Providers(host, t3BaseDir, item.TargetPath);
                agProvider |= detected.Any(h => h.Found && h.Kind is HostKind.AntigravityApp or HostKind.AntigravityCli);
                claudeProvider |= detected.Any(h => h.Found && h.Kind is HostKind.ClaudeCode or HostKind.ClaudeDesktop);
                codexProvider |= detected.Any(h => h.Found && h.Kind == HostKind.CodexCli);
                t3BundleCheck = T3CodeBundleSync.Check(
                    host,
                    item.SecondaryTargetPath,
                    t3BaseDir,
                    agProvider,
                    claudeProvider,
                    codexProvider,
                    models: config.Models);
                if (!t3BundleCheck.UpToDate)
                    upToDate = false;
            }

            McpProbeResult? mcpProbe = null;
            bool? mcpOk = null;
            if (registered)
            {
                if (skipMcpProbe)
                {
                    mcpOk = null;
                }
                else if (registeredCmd is not null)
                {
                    var key = $"{registeredCmd.Command}\0{string.Join('\0', registeredCmd.Args)}";
                    if (!probeCache.TryGetValue(key, out mcpProbe))
                    {
                        mcpProbe = probeMcp(registeredCmd);
                        probeCache[key] = mcpProbe;
                    }

                    mcpOk = mcpProbe.Ok;
                }
                else
                {
                    mcpProbe = new McpProbeResult(false, 0, "missing or invalid mcpServers.subcore entry");
                    mcpOk = false;
                }
            }

            CheckStatus status;
            string detail;
            string? fix = null;

            if (!registered)
            {
                status = CheckStatus.Warn;
                detail = $"{method}, not registered";
                fix = "Run: subcore install";
            }
            else if (disabled)
            {
                status = CheckStatus.Warn;
                detail = item.Kind == HostKind.T3Code
                    ? $"{method}, registered (mcpServers.subcore is disabled in settings.json)"
                    : $"{method}, registered (disabled in host config)";
                fix = item.Kind == HostKind.T3Code
                    ? $"Enable mcpServers.subcore in {item.TargetPath}"
                    : "Enable the subcore plugin in host settings";
            }
            else if (mcpProbe is { Ok: false })
            {
                status = CheckStatus.Fail;
                detail = $"{method}, registered, MCP failed: {mcpProbe.Detail}";
                fix = "Run: subcore install and ensure subcore-mcp starts cleanly";
            }
            else if (item.Kind == HostKind.T3Code && t3Info.DisabledByAgentList)
            {
                status = CheckStatus.Warn;
                detail = $"{method}, registered, but disabledAgentMcpServers contains \"subcore\" (blocks subcore in claudeAgent via deniedMcpServers)";
                fix = $"Remove \"subcore\" from disabledAgentMcpServers in {item.TargetPath}";
            }
            else if (item.Kind == HostKind.ClaudeCode &&
                     t3HasSubcoreMcp &&
                     t3Server.DisabledByAgentList &&
                     !File.Exists(Path.Combine(item.TargetPath, ".mcp.json")))
            {
                status = CheckStatus.Warn;
                detail = $"{method}, delegated to T3 Code, but blocked by disabledAgentMcpServers";
                fix = $"Remove \"subcore\" from disabledAgentMcpServers in {t3Detected!.TargetPath}";
            }
            else if (item.Kind == HostKind.T3Code &&
                     T3CodeSettings.FindDuplicateSources(host, detected, t3SettingsPath: null) is { Count: > 0 } duplicateConflicts)
            {
                status = CheckStatus.Warn;
                detail = $"{method}, registered, duplicate subcore MCP detected: {string.Join("; ", duplicateConflicts)}";
                fix = "Remove duplicate subcore MCP entries from ~/.claude.json or ~/.claude/skills/subcore/.mcp.json so T3 Code owns mcpServers.subcore";
            }
            else if (!upToDate)
            {
                status = CheckStatus.Warn;
                var mcpSuffix = mcpProbe is { Detail.Length: > 0 } ? $", {mcpProbe.Detail}" : "";
                detail = t3BundleCheck is { UpToDate: false, Issues.Count: > 0 }
                    ? $"{method}, registered (skills/bundle drift: {string.Join("; ", t3BundleCheck.Issues.Take(2))}){mcpSuffix}"
                    : $"{method}, registered (outdated){mcpSuffix}";
                fix = "Run: subcore install to update";
            }
            else
            {
                status = CheckStatus.Ok;
                var mcpSuffix = mcpProbe is { Detail.Length: > 0 } ? $", {mcpProbe.Detail}" : "";
                detail = $"{method}, registered & up to date{mcpSuffix}";
            }

            items.Add(new HostDoctorItem(
                item.Id,
                item.DisplayName,
                Found: true,
                item.InstallMethod,
                status,
                registered,
                upToDate,
                mcpOk,
                item.TargetPath,
                detail,
                fix));
        }

        return items;
    }

    private static (bool Registered, bool UpToDate, McpServerCommand? RegisteredCmd, bool Disabled) InspectHost(
        HostEnvironment host,
        DetectedHost item,
        McpServerCommand? expectedMcp,
        bool t3ManagesMcp,
        McpServerCommand? t3McpCommand,
        ModelsConfig? models,
        bool t3OwnsCodexAgentsMd = false)
    {
        switch (item.Kind)
        {
            case HostKind.AntigravityApp:
            case HostKind.AntigravityCli:
                {
                    var pluginJson = Path.Combine(item.TargetPath, "plugin.json");
                    var mcpConfig = Path.Combine(item.TargetPath, "mcp_config.json");
                    var registered = File.Exists(pluginJson) && File.Exists(mcpConfig);
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.Matches(item.TargetPath, PluginBundle.Antigravity(expectedMcp, models));
                    var cmd = PluginBundle.TryReadRegisteredServer(mcpConfig);
                    var disabled = IsAntigravityDisabled(host);
                    return (registered, upToDate, cmd, disabled);
                }

            case HostKind.ClaudeCode:
                {
                    var pluginJson = Path.Combine(item.TargetPath, ".claude-plugin", "plugin.json");
                    var mcpJson = Path.Combine(item.TargetPath, ".mcp.json");
                    var delegatedToT3 = t3ManagesMcp && !File.Exists(mcpJson);
                    var registered = File.Exists(pluginJson) && (File.Exists(mcpJson) || delegatedToT3);
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.Matches(item.TargetPath, PluginBundle.ClaudeCode(expectedMcp, includeMcpConfig: !t3ManagesMcp, models: models));
                    var cmd = delegatedToT3 ? t3McpCommand : PluginBundle.TryReadRegisteredServer(mcpJson);
                    var disabled = IsClaudeCodeDisabled(host);
                    return (registered, upToDate, cmd, disabled);
                }

            case HostKind.ClaudeDesktop:
                {
                    var cmd = PluginBundle.TryReadRegisteredServer(item.TargetPath);
                    var registered = cmd is not null;
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.ClaudeDesktopHasServer(item.TargetPath, expectedMcp) &&
                        item.SecondaryTargetPath is not null &&
                        PluginBundle.Matches(item.SecondaryTargetPath, PluginBundle.ClaudeCode(expectedMcp, includeMcpConfig: !t3ManagesMcp, models: models));
                    return (registered, upToDate, cmd, false);
                }

            case HostKind.CodexCli:
                {
                    var (cmd, disabled) = PluginBundle.TryReadCodexServer(item.TargetPath);
                    var registered = cmd is not null;
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.CodexHasServer(item.TargetPath, expectedMcp);
                    if (upToDate)
                    {
                        var codexDir = Path.GetDirectoryName(item.TargetPath);
                        if (!string.IsNullOrEmpty(codexDir))
                        {
                            var agentsMdPath = Path.Combine(codexDir, "AGENTS.md");
                            if (ModelRoutingCompiler.HasManagedOutput(models))
                            {
                                upToDate = ManagedBlockMatches(agentsMdPath, PluginBundle.RulesAgentsMarkdown(models));
                            }
                            else if (!t3OwnsCodexAgentsMd && ContainsManagedBlock(agentsMdPath))
                            {
                                upToDate = false;
                            }
                        }
                    }

                    return (registered, upToDate, cmd, disabled);
                }

            case HostKind.Cursor:
                {
                    var cmd = PluginBundle.TryReadRegisteredServer(item.TargetPath);
                    var registered = cmd is not null;
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.HasStandardMcpServer(item.TargetPath, expectedMcp);
                    return (registered, upToDate, cmd, false);
                }

            case HostKind.OpenCode:
                {
                    var (cmd, disabled) = PluginBundle.TryReadOpenCodeServer(item.TargetPath);
                    var registered = cmd is not null;
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.OpenCodeHasServer(item.TargetPath, expectedMcp) &&
                        PluginBundle.OpenCodeMatchesRouting(item.TargetPath, models);
                    return (registered, upToDate, cmd, disabled);
                }

            case HostKind.VsCode:
                {
                    var cmd = PluginBundle.TryReadVsCodeServer(item.TargetPath);
                    var registered = cmd is not null;
                    var upToDate = expectedMcp is not null &&
                        PluginBundle.VsCodeHasServer(item.TargetPath, expectedMcp);
                    return (registered, upToDate, cmd, false);
                }

            case HostKind.T3Code:
                {
                    var (cmd, disabled, _, _) = T3CodeSettings.TryReadServer(item.TargetPath);
                    var registered = cmd is not null;
                    var upToDate = expectedMcp is not null &&
                        T3CodeSettings.HasCanonicalServer(item.TargetPath, expectedMcp, host.IsWindows);
                    return (registered, upToDate, cmd, disabled);
                }

            default:
                return (false, false, null, false);
        }
    }

    private static bool IsAntigravityDisabled(HostEnvironment host)
    {
        var path = Path.Combine(host.Home, ".gemini", "config", "config.json");
        var root = TryReadJsonObject(path);
        var enabled = root?["plugins"]?["subcore"]?["enabled"];
        return enabled is JsonValue val && val.TryGetValue<bool>(out var flag) && !flag;
    }

    private static bool IsClaudeCodeDisabled(HostEnvironment host)
    {
        var path = Path.Combine(host.Home, ".claude", "settings.json");
        var root = TryReadJsonObject(path);
        var enabled = root?["enabledPlugins"]?["subcore@skills-dir"];
        return enabled is JsonValue val && val.TryGetValue<bool>(out var flag) && !flag;
    }

    private static JsonObject? TryReadJsonObject(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonNode.Parse(File.ReadAllText(path, Utf8NoBom)) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static IReadOnlyList<DoctorItem> CheckPaths(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides)
    {
        var items = new List<DoctorItem>(4);
        var paths = new PathResolver(host, config, overrides);

        ResolvedPath? gameDir = null;
        try
        {
            gameDir = paths.GameDir();
            var install = GameInstall.Read(gameDir.Path);
            var manifest = SteamLocator.ManifestFor(gameDir.Path);
            var betaKey = manifest?.Block("UserConfig")?.Value("BetaKey") ?? manifest?.Value("BetaKey");
            var betaNote = !string.IsNullOrWhiteSpace(betaKey) && !string.Equals(betaKey, "public", StringComparison.OrdinalIgnoreCase)
                ? $", beta: {betaKey}"
                : string.Empty;

            if (install.Warnings.Count > 0)
            {
                items.Add(new DoctorItem(
                    "game",
                    CheckStatus.Warn,
                    $"{install.Version} ({gameDir.Path}){betaNote} — {string.Join("; ", install.Warnings)}",
                    "Verify RimWorld game files in Steam"));
            }
            else
            {
                items.Add(new DoctorItem(
                    "game",
                    CheckStatus.Ok,
                    $"{install.Version} ({gameDir.Path}){betaNote}"));
            }
        }
        catch (SubcoreException ex)
        {
            items.Add(new DoctorItem(
                "game",
                CheckStatus.Fail,
                ex.Message,
                "Install RimWorld via native Steam or set game_dir in ~/.config/subcore/config.json"));
        }

        try
        {
            var modsDir = paths.ModsDir();
            if (gameDir is not null)
            {
                try
                {
                    _ = GameLauncher.GameModsDir(paths);
                    items.Add(new DoctorItem("mods", CheckStatus.Ok, modsDir.Path));
                }
                catch (SubcoreException ex)
                {
                    items.Add(new DoctorItem(
                        "mods",
                        CheckStatus.Warn,
                        ex.Message,
                        $"Point mods_dir at {Path.Combine(gameDir.Path, "Mods")} to enable test launches"));
                }
            }
            else
            {
                items.Add(new DoctorItem("mods", CheckStatus.Ok, modsDir.Path));
            }
        }
        catch (SubcoreException ex)
        {
            items.Add(new DoctorItem(
                "mods",
                CheckStatus.Fail,
                ex.Message,
                "Create the mods folder or set mods_dir in ~/.config/subcore/config.json"));
        }

        var logPath = FindLatestLog(host);
        items.Add(logPath is not null
            ? new DoctorItem("log", CheckStatus.Ok, logPath)
            : new DoctorItem("log", CheckStatus.Warn, "no log found yet", "Run: subcore launch <mod>"));

        try
        {
            var projectsDir = paths.ProjectsDir();
            items.Add(new DoctorItem("projects", CheckStatus.Ok, projectsDir.Path));
        }
        catch (SubcoreException ex)
        {
            items.Add(new DoctorItem(
                "projects",
                CheckStatus.Warn,
                ex.Message,
                "Create ~/Projects or set projects_dir in ~/.config/subcore/config.json"));
        }

        return items;
    }

    private static DoctorItem CheckLink(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides)
    {
        var aboutPath = Path.Combine(LinkMod.ShippedFolder, "About", "About.xml");
        var dllPath = Path.Combine(LinkMod.ShippedFolder, "1.7", "Assemblies", "Subcore.Link.dll");
        if (!File.Exists(aboutPath) || !File.Exists(dllPath))
        {
            return new DoctorItem(
                "link",
                CheckStatus.Fail,
                $"Subcore Link mod missing or incomplete at {LinkMod.ShippedFolder}",
                "Rebuild or reinstall Subcore so link/About/About.xml and link/1.7/Assemblies/Subcore.Link.dll exist.");
        }

        try
        {
            var resolver = new PathResolver(host, config, overrides);
            var modsDir = GameLauncher.GameModsDir(resolver);
            var installedDll = Path.Combine(modsDir, LinkMarkers.PackageId, "1.7", "Assemblies", "Subcore.Link.dll");
            if (File.Exists(installedDll))
            {
                var matches = File.ReadAllBytes(dllPath).AsSpan().SequenceEqual(File.ReadAllBytes(installedDll));
                return matches
                    ? new DoctorItem("link", CheckStatus.Ok, $"v{LinkMarkers.LinkVersion} (shipped & installed in game Mods)")
                    : new DoctorItem(
                        "link",
                        CheckStatus.Warn,
                        $"v{LinkMarkers.LinkVersion} (shipped; game Mods copy differs)",
                        "Launch a test game to update Subcore.Link in game Mods automatically.");
            }

            return new DoctorItem("link", CheckStatus.Ok, $"v{LinkMarkers.LinkVersion} (shipped; installed in game Mods on launch)");
        }
        catch (SubcoreException)
        {
            return new DoctorItem("link", CheckStatus.Ok, $"v{LinkMarkers.LinkVersion} (shipped at {LinkMod.ShippedFolder})");
        }
    }

    internal static IReadOnlyList<DoctorItem> CheckModelRouting(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        IReadOnlyList<DetectedHost> detected,
        McpServerCommand? expectedMcp)
    {
        if (config.Models is null || !config.Models.Enabled)
            return [];

        ResolvedModelsConfig resolved;
        try
        {
            resolved = ModelRoutingResolver.Resolve(config);
        }
        catch (SubcoreException ex)
        {
            return
            [
                new DoctorItem(
                    "models-config",
                    CheckStatus.Fail,
                    ex.Message,
                    "Fix the models section in ~/.config/subcore/config.json"),
            ];
        }

        var (availableProviders, disabledInT3, disabledInHost, t3Detected) =
            CollectProviderAvailability(host, detected);

        var items = new List<DoctorItem>();
        var reportedAliases = new HashSet<string>(StringComparer.Ordinal);
        var configuredRoles = resolved.Roles
            .Where(r => r.Source != RoleBindingSource.Inherit && r.Target is not null)
            .ToList();
        var hasProviderWarning = false;

        foreach (var role in configuredRoles)
        {
            var target = role.Target!;
            if (IsProviderAvailable(target.Provider, availableProviders))
            {
                if (role.Fallback is { } fallback &&
                    !IsProviderAvailable(fallback.Provider, availableProviders))
                {
                    hasProviderWarning = true;
                    if (!string.IsNullOrWhiteSpace(fallback.AliasName))
                        reportedAliases.Add(fallback.AliasName);

                    var fbProvider = T3CodeSettings.CanonicalProviderKey(fallback.Provider!);
                    var fbReason = UnavailableReason(fbProvider, disabledInT3, disabledInHost);
                    var primaryLabel = FormatModelTarget(target);
                    var fbFix = BuildProviderFix(fbProvider, role.Role, disabledInT3, disabledInHost, t3Detected);
                    items.Add(new DoctorItem(
                        $"models-fallback:{role.Role}",
                        CheckStatus.Warn,
                        $"role '{role.Role}' works with '{primaryLabel}', but its fallback uses {fbProvider}, which is not available here ({fbReason}), so without the primary this role will use your session's model",
                        fbFix));
                }

                continue;
            }

            hasProviderWarning = true;
            if (!string.IsNullOrWhiteSpace(target.AliasName))
                reportedAliases.Add(target.AliasName);

            var canonicalProvider = T3CodeSettings.CanonicalProviderKey(target.Provider!);
            var reason = UnavailableReason(canonicalProvider, disabledInT3, disabledInHost);

            string detail;
            if (role.Fallback is not null)
            {
                if (IsProviderAvailable(role.Fallback.Provider, availableProviders))
                {
                    detail = $"role '{role.Role}' uses {canonicalProvider}, which is not available here ({reason}); it will use fallback '{FormatModelTarget(role.Fallback)}' instead";
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(role.Fallback.AliasName))
                        reportedAliases.Add(role.Fallback.AliasName);
                    var fbProvider = T3CodeSettings.CanonicalProviderKey(role.Fallback.Provider!);
                    detail = $"role '{role.Role}' uses {canonicalProvider}, which is not available here ({reason}), and its fallback {fbProvider} is also not available, so this role will use your session's model";
                }
            }
            else
            {
                detail = $"role '{role.Role}' uses {canonicalProvider}, which is not available here ({reason}), so this role will use your session's model";
            }

            var fix = BuildProviderFix(canonicalProvider, role.Role, disabledInT3, disabledInHost, t3Detected);
            items.Add(new DoctorItem($"models-role:{role.Role}", CheckStatus.Warn, detail, fix));
        }

        foreach (var (aliasName, aliasTarget) in resolved.Aliases.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (reportedAliases.Contains(aliasName) || IsProviderAvailable(aliasTarget.Provider, availableProviders))
                continue;

            hasProviderWarning = true;
            var canonicalProvider = T3CodeSettings.CanonicalProviderKey(aliasTarget.Provider!);
            var reason = UnavailableReason(canonicalProvider, disabledInT3, disabledInHost);
            var fix = BuildAliasFix(canonicalProvider, aliasName, disabledInT3, disabledInHost, t3Detected);
            items.Add(new DoctorItem(
                $"models-alias:{aliasName}",
                CheckStatus.Warn,
                $"alias '{aliasName}' uses {canonicalProvider}, which is not available here ({reason})",
                fix));
        }

        if (!hasProviderWarning)
        {
            var roleWord = configuredRoles.Count == 1 ? "role" : "roles";
            items.Add(new DoctorItem(
                "models-providers",
                CheckStatus.Ok,
                $"enabled ({configuredRoles.Count} {roleWord} configured, all providers available)"));
        }

        items.AddRange(CheckModelRoutingSync(host, config, overrides, detected, expectedMcp));

        return items;
    }

    internal static (
        HashSet<string> Available,
        HashSet<string> DisabledInT3,
        Dictionary<string, (string Reason, string FixPrefix)> DisabledInHost,
        DetectedHost? T3Detected)
        CollectProviderAvailability(HostEnvironment host, IReadOnlyList<DetectedHost> detected)
    {
        var available = new HashSet<string>(StringComparer.Ordinal);
        var disabledInT3 = new HashSet<string>(StringComparer.Ordinal);
        var disabledInHost = new Dictionary<string, (string Reason, string FixPrefix)>(StringComparer.Ordinal);

        var claudeDesktopFound = detected.Any(h => h.Found && h.Kind == HostKind.ClaudeDesktop);
        var claudeCodeFound = detected.Any(h => h.Found && h.Kind == HostKind.ClaudeCode);
        if (claudeDesktopFound)
        {
            available.Add("claude");
        }
        else if (claudeCodeFound)
        {
            if (IsClaudeCodeDisabled(host))
                disabledInHost["claude"] = ("disabled in ~/.claude/settings.json", "Enable subcore@skills-dir in ~/.claude/settings.json");
            else
                available.Add("claude");
        }

        if (detected.Any(h => h.Found && h.Kind is HostKind.AntigravityApp or HostKind.AntigravityCli))
        {
            if (IsAntigravityDisabled(host))
                disabledInHost["antigravity"] = ("disabled in Antigravity config (~/.gemini/config/config.json)", "Enable plugins.subcore.enabled in ~/.gemini/config/config.json");
            else
                available.Add("antigravity");
        }
        if (detected.Any(h => h.Found && h.Kind == HostKind.CodexCli))
            available.Add("codex");
        if (detected.Any(h => h.Found && h.Kind == HostKind.Cursor))
            available.Add("cursor");
        if (detected.Any(h => h.Found && h.Kind == HostKind.OpenCode))
            available.Add("opencode");
        if (detected.Any(h => h.Found && h.Kind == HostKind.VsCode))
            available.Add("vscode");

        var t3Detected = detected.FirstOrDefault(h => h.Found && h.Kind == HostKind.T3Code);
        if (t3Detected is not null)
        {
            available.Add("t3-code");
            foreach (var inst in T3CodeSettings.ReadProviderInstances(t3Detected.TargetPath))
            {
                var canonical = T3CodeSettings.CanonicalProviderKey(inst.Driver);
                if (string.IsNullOrEmpty(canonical))
                    continue;

                if (inst.Enabled)
                    available.Add(canonical);
                else
                    disabledInT3.Add(canonical);
            }
        }

        return (available, disabledInT3, disabledInHost, t3Detected);
    }

    private static bool IsProviderAvailable(string? provider, HashSet<string> availableProviders)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return true;

        var canonical = T3CodeSettings.CanonicalProviderKey(provider);
        return string.IsNullOrEmpty(canonical)
            || string.Equals(canonical, "inherit", StringComparison.Ordinal)
            || availableProviders.Contains(canonical);
    }

    private static string UnavailableReason(
        string canonicalProvider,
        HashSet<string> disabledInT3,
        Dictionary<string, (string Reason, string FixPrefix)> disabledInHost)
    {
        if (disabledInT3.Contains(canonicalProvider))
            return "disabled in T3 Code settings.json";
        if (disabledInHost.TryGetValue(canonicalProvider, out var info))
            return info.Reason;
        return "not installed";
    }

    private static string BuildProviderFix(
        string canonicalProvider,
        string roleName,
        HashSet<string> disabledInT3,
        Dictionary<string, (string Reason, string FixPrefix)> disabledInHost,
        DetectedHost? t3Detected)
    {
        var roleGuidance = $"subcore config roles set {roleName} ... or subcore config roles reset {roleName}";
        if (disabledInT3.Contains(canonicalProvider) && t3Detected is not null)
            return $"Enable {canonicalProvider} in {t3Detected.TargetPath}, or run: {roleGuidance}";
        if (disabledInHost.TryGetValue(canonicalProvider, out var info))
            return $"{info.FixPrefix}, or run: {roleGuidance}";
        return $"Install {canonicalProvider}, or run: {roleGuidance}";
    }

    private static string BuildAliasFix(
        string canonicalProvider,
        string aliasName,
        HashSet<string> disabledInT3,
        Dictionary<string, (string Reason, string FixPrefix)> disabledInHost,
        DetectedHost? t3Detected)
    {
        var aliasGuidance = $"update or remove alias '{aliasName}' in ~/.config/subcore/config.json";
        if (disabledInT3.Contains(canonicalProvider) && t3Detected is not null)
            return $"Enable {canonicalProvider} in {t3Detected.TargetPath}, or {aliasGuidance}";
        if (disabledInHost.TryGetValue(canonicalProvider, out var info))
            return $"{info.FixPrefix}, or {aliasGuidance}";
        return $"Install {canonicalProvider}, or {aliasGuidance}";
    }

    private static IReadOnlyList<DoctorItem> CheckModelRoutingSync(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        IReadOnlyList<DetectedHost> detected,
        McpServerCommand? expectedMcp)
    {
        var t3Detected = detected.FirstOrDefault(h => h.Kind == HostKind.T3Code && h.Found);
        var t3Server = t3Detected is not null
            ? T3CodeSettings.TryReadServer(t3Detected.TargetPath)
            : default;
        var t3ManagesMcp = t3Detected is not null &&
            t3Server.Command is not null &&
            !t3Server.Disabled;

        var checkedCount = 0;
        var driftedTargets = new List<string>();
        var modErrorItems = new List<DoctorItem>();

        foreach (var item in detected)
        {
            if (!item.Found)
                continue;

            switch (item.Kind)
            {
                case HostKind.T3Code:
                    if (t3Server.Command is not null && !string.IsNullOrWhiteSpace(item.SecondaryTargetPath))
                    {
                        var t3BaseDir = T3CodeSettings.ResolveBaseDir(host, item.TargetPath);
                        var (agProvider, claudeProvider, codexProvider) =
                            T3CodeBundleSync.DetectActiveT3Providers(host, t3BaseDir, item.TargetPath);
                        agProvider |= detected.Any(h => h.Found && h.Kind is HostKind.AntigravityApp or HostKind.AntigravityCli);
                        claudeProvider |= detected.Any(h => h.Found && h.Kind is HostKind.ClaudeCode or HostKind.ClaudeDesktop);
                        codexProvider |= detected.Any(h => h.Found && h.Kind == HostKind.CodexCli);
                        var t3Check = T3CodeBundleSync.Check(
                            host,
                            item.SecondaryTargetPath,
                            t3BaseDir,
                            agProvider,
                            claudeProvider,
                            codexProvider,
                            models: config.Models);
                        if (t3Check.Installed)
                        {
                            checkedCount++;
                            if (!t3Check.UpToDate)
                                driftedTargets.Add(item.Id);
                        }
                    }

                    break;

                case HostKind.AntigravityApp:
                case HostKind.AntigravityCli:
                    if (expectedMcp is not null &&
                        File.Exists(Path.Combine(item.TargetPath, "plugin.json")) &&
                        File.Exists(Path.Combine(item.TargetPath, "mcp_config.json")))
                    {
                        checkedCount++;
                        if (!PluginBundle.Matches(item.TargetPath, PluginBundle.Antigravity(expectedMcp, config.Models)))
                            driftedTargets.Add(item.Id);
                    }

                    break;

                case HostKind.ClaudeCode:
                    {
                        var pluginJson = Path.Combine(item.TargetPath, ".claude-plugin", "plugin.json");
                        var mcpJson = Path.Combine(item.TargetPath, ".mcp.json");
                        var registered = File.Exists(pluginJson) && (File.Exists(mcpJson) || t3ManagesMcp);
                        if (registered && expectedMcp is not null)
                        {
                            checkedCount++;
                            if (!PluginBundle.Matches(item.TargetPath, PluginBundle.ClaudeCode(expectedMcp, includeMcpConfig: !t3ManagesMcp, models: config.Models)))
                                driftedTargets.Add(item.Id);
                        }

                        break;
                    }

                case HostKind.ClaudeDesktop:
                    if (expectedMcp is not null &&
                        PluginBundle.TryReadRegisteredServer(item.TargetPath) is not null &&
                        item.SecondaryTargetPath is not null)
                    {
                        checkedCount++;
                        if (!PluginBundle.Matches(item.SecondaryTargetPath, PluginBundle.ClaudeCode(expectedMcp, includeMcpConfig: !t3ManagesMcp, models: config.Models)))
                            driftedTargets.Add(item.Id);
                    }

                    break;

                case HostKind.OpenCode:
                    if (PluginBundle.TryReadOpenCodeServer(item.TargetPath).Command is not null)
                    {
                        checkedCount++;
                        if (!PluginBundle.OpenCodeMatchesRouting(item.TargetPath, config.Models))
                            driftedTargets.Add(item.Id);
                    }

                    break;

                case HostKind.CodexCli:
                    if (PluginBundle.TryReadCodexServer(item.TargetPath).Command is not null)
                    {
                        var codexDir = Path.GetDirectoryName(item.TargetPath);
                        if (!string.IsNullOrEmpty(codexDir))
                        {
                            checkedCount++;
                            var agentsMdPath = Path.Combine(codexDir, "AGENTS.md");
                            if (!ManagedBlockMatches(agentsMdPath, PluginBundle.RulesAgentsMarkdown(config.Models)))
                                driftedTargets.Add(item.Id);
                        }
                    }

                    break;
            }
        }

        string? projectsDir = null;
        try
        {
            projectsDir = new PathResolver(host, config, overrides).ProjectsDir().Path;
        }
        catch (SubcoreException)
        {
            projectsDir = config.ProjectsDir;
        }

        if (!string.IsNullOrWhiteSpace(projectsDir) && Directory.Exists(projectsDir))
        {
            var ignoreSet = new HashSet<string>(config.IgnoreProjects ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.GetDirectories(projectsDir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var modName = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(modName) || modName.StartsWith('.') || ignoreSet.Contains(modName))
                    continue;

                var modConfigPath = Path.Combine(dir, ModConfig.FileName);
                if (!File.Exists(modConfigPath) || !ModRepo.IsRepo(dir))
                    continue;

                try
                {
                    var modConfig = ModConfig.Load(modConfigPath);
                    if (modConfig.Models is null)
                        continue;

                    _ = ModelRoutingResolver.Resolve(config, modConfig);

                    if (!File.Exists(Path.Combine(dir, "AGENTS.md")))
                        continue;

                    AgentsToolMode[] modes = [AgentsToolMode.Mcp, AgentsToolMode.Cli, AgentsToolMode.Both];
                    var anyUpToDate = false;
                    string? checkError = null;
                    foreach (var mode in modes)
                    {
                        var checkResult = AgentsFileGenerator.Check(
                            new AgentsRequest(dir, Mode: mode, Shims: [], GlobalModels: config.Models));
                        if (!string.IsNullOrWhiteSpace(checkResult.Error))
                        {
                            checkError = checkResult.Error;
                            break;
                        }

                        if (checkResult.Ok && checkResult.Status == AgentsCheckStatus.UpToDate)
                        {
                            anyUpToDate = true;
                            break;
                        }
                    }

                    if (checkError is not null)
                    {
                        modErrorItems.Add(new DoctorItem(
                            $"models-mod:{modName}",
                            CheckStatus.Warn,
                            $"invalid model settings in {modName}/subcore.json: {checkError}",
                            $"Fix the models section in {modConfigPath}"));
                    }
                    else
                    {
                        checkedCount++;
                        if (!anyUpToDate)
                            driftedTargets.Add($"mod:{modName}");
                    }
                }
                catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or JsonException)
                {
                    modErrorItems.Add(new DoctorItem(
                        $"models-mod:{modName}",
                        CheckStatus.Warn,
                        $"invalid model settings in {modName}/subcore.json: {ex.Message}",
                        $"Fix the models section in {modConfigPath}"));
                }
            }
        }

        var syncItems = new List<DoctorItem>(modErrorItems.Count + 1);
        syncItems.AddRange(modErrorItems);
        if (driftedTargets.Count > 0)
        {
            var hasHostDrift = driftedTargets.Any(t => !t.StartsWith("mod:", StringComparison.Ordinal));
            var hasModDrift = driftedTargets.Any(t => t.StartsWith("mod:", StringComparison.Ordinal));
            var syncFix = (hasHostDrift, hasModDrift) switch
            {
                (true, true) => "Run: subcore install, and subcore agents sync in the listed mod folders",
                (true, false) => "Run: subcore install",
                (false, true) => "Run: subcore agents sync in the listed mod folders",
                _ => "Run: subcore install",
            };
            syncItems.Add(new DoctorItem(
                "models-sync",
                CheckStatus.Warn,
                $"these still have old model settings: {string.Join(", ", driftedTargets)}",
                syncFix));
        }
        else if (checkedCount > 0)
        {
            syncItems.Add(new DoctorItem("models-sync", CheckStatus.Ok, "all assistants match your model settings"));
        }

        return syncItems;
    }

    private static bool ContainsManagedBlock(string path)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            var text = File.ReadAllText(path, Utf8NoBom);
            var begin = text.IndexOf(T3CodeBundleSync.BeginMarker, StringComparison.Ordinal);
            var end = begin >= 0
                ? text.IndexOf(T3CodeBundleSync.EndMarker, begin + T3CodeBundleSync.BeginMarker.Length, StringComparison.Ordinal)
                : -1;
            return begin >= 0 && end > begin;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool ManagedBlockMatches(string path, string rulesMarkdown)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            var text = File.ReadAllText(path, Utf8NoBom).Replace("\r\n", "\n", StringComparison.Ordinal);
            var expectedBlock = $"{T3CodeBundleSync.BeginMarker}\n{rulesMarkdown.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n')}\n{T3CodeBundleSync.EndMarker}";
            var begin = text.IndexOf(T3CodeBundleSync.BeginMarker, StringComparison.Ordinal);
            var end = begin >= 0
                ? text.IndexOf(T3CodeBundleSync.EndMarker, begin + T3CodeBundleSync.BeginMarker.Length, StringComparison.Ordinal)
                : -1;
            if (begin < 0 || end < 0)
                return false;

            var actualBlock = text.Substring(begin, end + T3CodeBundleSync.EndMarker.Length - begin);
            return string.Equals(actualBlock, expectedBlock, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string FormatModelTarget(ResolvedModelTarget target)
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

    private static string? FindLatestLog(HostEnvironment host)
    {
        var profileLog = TestProfile.All(host)
            .OrderByDescending(p =>
            {
                var runFile = TestRun.FilePath(p);
                return File.Exists(runFile)
                    ? File.GetLastWriteTimeUtc(runFile)
                    : File.Exists(p.PlayerLog)
                        ? File.GetLastWriteTimeUtc(p.PlayerLog)
                        : DateTime.MinValue;
            })
            .Select(p => p.PlayerLog)
            .FirstOrDefault(File.Exists);

        if (profileLog is not null)
            return profileLog;

        return PlatformPaths.FindRimWorldPlayerLog(host);
    }

    private static IReadOnlyList<DoctorItem> CheckPrerequisites(
        HostEnvironment host,
        Func<string, IReadOnlyList<string>, (bool Found, int ExitCode, string Output)> runCommand,
        Func<bool> hasVulkanLoader,
        IReadOnlyList<string> vulkanIcdDirs)
    {
        var items = new List<DoctorItem>(4)
        {
            CheckDotnetSdk(runCommand),
            CheckGit(runCommand),
            CheckGlslang(runCommand),
            CheckVulkan(host, runCommand, hasVulkanLoader, vulkanIcdDirs),
        };
        return items;
    }

    private static DoctorItem CheckDotnetSdk(
        Func<string, IReadOnlyList<string>, (bool Found, int ExitCode, string Output)> runCommand)
    {
        var (found, exitCode, output) = runCommand("dotnet", ["--list-sdks"]);
        if (found && exitCode == 0)
        {
            var net10Versions = output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                .Where(v => v is not null && v.StartsWith("10.", StringComparison.Ordinal))
                .OrderBy(v => v, StringComparer.Ordinal)
                .ToList();

            if (net10Versions.Count > 0)
                return new DoctorItem("dotnet-sdk", CheckStatus.Ok, $".NET SDK {net10Versions[^1]}");
        }

        return new DoctorItem(
            "dotnet-sdk",
            CheckStatus.Fail,
            "no .NET 10 SDK found",
            "Install the .NET 10 SDK (needed for C# mod builds).");
    }

    private static DoctorItem CheckGit(
        Func<string, IReadOnlyList<string>, (bool Found, int ExitCode, string Output)> runCommand)
    {
        var (found, exitCode, output) = runCommand("git", ["--version"]);
        if (found && exitCode == 0 && !string.IsNullOrWhiteSpace(output))
        {
            var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
            return new DoctorItem("git", CheckStatus.Ok, line);
        }

        return new DoctorItem("git", CheckStatus.Fail, "git not found", "Install git.");
    }

    private static DoctorItem CheckGlslang(
        Func<string, IReadOnlyList<string>, (bool Found, int ExitCode, string Output)> runCommand)
    {
        var (found, exitCode, output) = runCommand("glslangValidator", ["--version"]);
        if (found && exitCode == 0)
        {
            var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return new DoctorItem("glslangValidator", CheckStatus.Ok, string.IsNullOrWhiteSpace(line) ? "available" : line);
        }

        return new DoctorItem(
            "glslangValidator",
            CheckStatus.Warn,
            "not found (optional, for shader mods)",
            "Install glslang if you work on shader mods.");
    }

    private static DoctorItem CheckVulkan(
        HostEnvironment host,
        Func<string, IReadOnlyList<string>, (bool Found, int ExitCode, string Output)> runCommand,
        Func<bool> hasVulkanLoader,
        IReadOnlyList<string> vulkanIcdDirs)
    {
        var (found, exitCode, _) = runCommand("vulkaninfo", ["--summary"]);
        if (found && exitCode == 0)
            return new DoctorItem("vulkan", CheckStatus.Ok, "vulkaninfo ok");

        if (!hasVulkanLoader())
        {
            var loaderName = host.IsWindows ? "vulkan-1.dll" : "libvulkan.so.1";
            return new DoctorItem(
                "vulkan",
                CheckStatus.Fail,
                $"{loaderName} not found",
                host.IsWindows
                    ? "Install updated GPU drivers with Vulkan runtime support."
                    : "Install vulkan-icd-loader and a Vulkan GPU driver.");
        }

        if (host.IsWindows)
            return new DoctorItem("vulkan", CheckStatus.Ok, "vulkan-1.dll available");

        var icds = CollectVulkanIcds(host, vulkanIcdDirs);
        if (icds.Count == 0)
        {
            return new DoctorItem(
                "vulkan",
                CheckStatus.Fail,
                "libvulkan.so.1 found, but no Vulkan ICD manifests found",
                "Install a Vulkan GPU driver (e.g. vulkan-radeon, vulkan-intel, nvidia-utils, or vulkan-swrast).");
        }

        return new DoctorItem("vulkan", CheckStatus.Ok, $"libvulkan.so.1 ({string.Join(", ", icds)})");
    }

    private static List<string> CollectVulkanIcds(HostEnvironment host, IReadOnlyList<string> vulkanIcdDirs)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var varName in (string[])["VK_DRIVER_FILES", "VK_ICD_FILENAMES"])
        {
            var raw = host.Variable(varName);
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            foreach (var entry in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (File.Exists(entry))
                {
                    var name = Path.GetFileName(entry);
                    if (seen.Add(name))
                        names.Add(name);
                }
            }
        }

        foreach (var dir in vulkanIcdDirs)
        {
            if (!Directory.Exists(dir))
                continue;

            foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(file);
                if (seen.Add(name))
                    names.Add(name);
            }
        }

        return names;
    }

    private static (bool Found, int ExitCode, string Output) DefaultRunCommand(string command, IReadOnlyList<string> args)
    {
        var startInfo = new ProcessStartInfo(command)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        try
        {
            using var process = ChildProcess.StartWithoutInput(startInfo);
            if (process is null)
                return (false, -1, string.Empty);

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)CommandTimeout.TotalMilliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }

                return (true, -1, string.Empty);
            }

            Task.WaitAll([stdoutTask, stderrTask], TimeSpan.FromSeconds(1));
            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            var stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            var combined = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return (true, process.ExitCode, combined);
        }
        catch (Win32Exception)
        {
            return (false, -1, string.Empty);
        }
        catch (IOException)
        {
            return (false, -1, string.Empty);
        }
    }

    private static bool DefaultHasVulkanLoader()
    {
        if (OperatingSystem.IsWindows())
        {
            if (NativeLibrary.TryLoad("vulkan-1.dll", out var winHandle))
            {
                NativeLibrary.Free(winHandle);
                return true;
            }

            var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            return File.Exists(Path.Combine(systemRoot, "System32", "vulkan-1.dll"));
        }

        if (NativeLibrary.TryLoad("libvulkan.so.1", out var handle))
        {
            NativeLibrary.Free(handle);
            return true;
        }

        string[] candidates =
        [
            "/usr/lib/libvulkan.so.1",
            "/usr/lib64/libvulkan.so.1",
            "/usr/lib/x86_64-linux-gnu/libvulkan.so.1",
        ];
        return candidates.Any(File.Exists);
    }

    private static string FormatMethod(InstallMethod method) => method switch
    {
        InstallMethod.Unknown => "unknown",
        InstallMethod.Official => "official",
        InstallMethod.Aur => "AUR",
        InstallMethod.AppImage => "AppImage",
        InstallMethod.Tarball => "tarball",
        _ => method.ToString().ToLowerInvariant(),
    };
}
