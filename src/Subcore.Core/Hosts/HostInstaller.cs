using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public static class HostInstaller
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static IReadOnlyList<HostInstallResult> InstallAll(
        HostEnvironment host,
        SubcoreConfig config,
        McpServerCommand mcp,
        SystemPaths? system = null)
    {
        var detected = HostDetector.DetectAll(host, config, system);
        var t3Detected = detected.FirstOrDefault(h => h.Kind == HostKind.T3Code && h.Found);
        var t3ManagesMcp = t3Detected is not null && T3CodeSettings.CanManageSettings(t3Detected.TargetPath);

        string? t3BaseDir = null;
        var t3AgProvider = false;
        var t3ClaudeProvider = false;
        var t3CodexProvider = false;
        string? t3CodexAgentsMdPath = null;
        if (t3Detected is not null)
        {
            t3BaseDir = T3CodeSettings.ResolveBaseDir(host, t3Detected.TargetPath);
            (t3AgProvider, t3ClaudeProvider, t3CodexProvider) =
                T3CodeBundleSync.DetectActiveT3Providers(host, t3BaseDir, t3Detected.TargetPath);
            t3AgProvider |= detected.Any(h => h.Found && h.Kind is HostKind.AntigravityApp or HostKind.AntigravityCli);
            t3ClaudeProvider |= detected.Any(h => h.Found && h.Kind is HostKind.ClaudeCode or HostKind.ClaudeDesktop);
            t3CodexProvider |= detected.Any(h => h.Found && h.Kind == HostKind.CodexCli);
            if (t3CodexProvider && !string.IsNullOrWhiteSpace(t3Detected.SecondaryTargetPath))
                t3CodexAgentsMdPath = Path.GetFullPath(Path.Combine(host.Home, ".codex", "AGENTS.md"));
        }

        var synced = new Dictionary<string, InstallStatus>(host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var results = new List<HostInstallResult>(detected.Count);

        foreach (var item in detected)
        {
            if (!item.Found)
            {
                results.Add(new HostInstallResult(
                    item.Kind,
                    item.Id,
                    item.DisplayName,
                    Found: false,
                    item.InstallMethod,
                    InstallStatus.Skipped,
                    Path: null,
                    BackupPath: null,
                    Detail: "not found"));
                continue;
            }

            switch (item.Kind)
            {
                case HostKind.ClaudeCode:
                    {
                        var status = SyncCached(synced, item.TargetPath, PluginBundle.ClaudeCode(mcp, includeMcpConfig: !t3ManagesMcp, models: config.Models));
                        results.Add(new HostInstallResult(
                            item.Kind,
                            item.Id,
                            item.DisplayName,
                            Found: true,
                            item.InstallMethod,
                            status,
                            item.TargetPath,
                            BackupPath: null,
                            Detail: t3ManagesMcp
                                ? "MCP delegated to T3 Code (settings.json) to prevent duplicate subcore tool schemas."
                                : null));
                        break;
                    }

                case HostKind.AntigravityApp:
                case HostKind.AntigravityCli:
                    {
                        var status = SyncCached(synced, item.TargetPath, PluginBundle.Antigravity(mcp, models: config.Models));
                        results.Add(new HostInstallResult(
                            item.Kind,
                            item.Id,
                            item.DisplayName,
                            Found: true,
                            item.InstallMethod,
                            status,
                            item.TargetPath,
                            BackupPath: null,
                            Detail: null));
                        break;
                    }

                case HostKind.ClaudeDesktop:
                    {
                        var codeTabStatus = SyncCached(synced, item.SecondaryTargetPath!, PluginBundle.ClaudeCode(mcp, includeMcpConfig: !t3ManagesMcp, models: config.Models));
                        results.Add(InstallJsonConfigHost(
                            item,
                            mcp,
                            containerKey: "mcpServers",
                            PluginBundle.ClaudeDesktopHasServer,
                            PluginBundle.CreateServerNode,
                            detail: "Code tab uses native plugin; Chat tab uses claude_desktop_config.json (inspect/launch + MCP Prompts).",
                            secondaryStatus: codeTabStatus));
                        break;
                    }

                case HostKind.CodexCli:
                    {
                        var codexDir = Path.GetDirectoryName(item.TargetPath);
                        var codexAgentsMdPath = !string.IsNullOrEmpty(codexDir)
                            ? Path.GetFullPath(Path.Combine(codexDir, "AGENTS.md"))
                            : null;
                        var t3OwnsCodexAgentsMd = t3CodexAgentsMdPath is not null
                            && codexAgentsMdPath is not null
                            && string.Equals(
                                codexAgentsMdPath,
                                t3CodexAgentsMdPath,
                                host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                        results.Add(InstallCodexCli(item, mcp, config.Models, t3OwnsCodexAgentsMd));
                        break;
                    }

                case HostKind.Cursor:
                    {
                        results.Add(InstallJsonConfigHost(
                            item,
                            mcp,
                            containerKey: "mcpServers",
                            PluginBundle.HasStandardMcpServer,
                            PluginBundle.CreateServerNode));
                        break;
                    }

                case HostKind.OpenCode:
                    {
                        results.Add(InstallOpenCode(item, mcp, config.Models));
                        break;
                    }

                case HostKind.VsCode:
                    {
                        results.Add(InstallJsonConfigHost(
                            item,
                            mcp,
                            containerKey: "servers",
                            PluginBundle.VsCodeHasServer,
                            PluginBundle.CreateVsCodeServerNode));
                        break;
                    }

                case HostKind.T3Code:
                    {
                        var bundleStatus = InstallStatus.UpToDate;
                        if (!string.IsNullOrWhiteSpace(item.SecondaryTargetPath))
                        {
                            var bundleResult = T3CodeBundleSync.Sync(
                                host,
                                item.SecondaryTargetPath,
                                t3BaseDir!,
                                t3AgProvider,
                                t3ClaudeProvider,
                                t3CodexProvider,
                                config.Models);
                            if (bundleResult.Changed)
                                bundleStatus = InstallStatus.Installed;
                        }

                        results.Add(InstallJsonConfigHost(
                            item,
                            mcp,
                            containerKey: "mcpServers",
                            (path, expected) => T3CodeSettings.HasCanonicalServer(path, expected, host.IsWindows),
                            T3CodeSettings.CreateServerNode,
                            detail: "T3 Code watches settings.json and hot-reloads MCP changes for new threads (existing running threads may need a new thread or restart).",
                            secondaryStatus: bundleStatus));
                        break;
                    }
            }
        }

        return results;
    }

    private static InstallStatus SyncCached(
        Dictionary<string, InstallStatus> synced,
        string directory,
        PluginLayout layout)
    {
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (synced.TryGetValue(key, out var status))
            return status;

        status = SyncDirectory(key, layout);
        synced[key] = status;
        return status;
    }

    private static HostInstallResult InstallCodexCli(
        DetectedHost host,
        McpServerCommand mcp,
        ModelsConfig? models,
        bool t3OwnsCodexAgentsMd)
    {
        var configPath = host.TargetPath;
        string? existingText = null;
        var tomlUpToDate = false;
        if (File.Exists(configPath))
        {
            existingText = File.ReadAllText(configPath, Utf8NoBom);
            tomlUpToDate = CodexToml.HasServer(configPath, mcp);
        }

        string? backupPath = null;
        if (!tomlUpToDate)
        {
            if (!CodexToml.TryUpsertServer(existingText, mcp, out var updatedText))
            {
                return new HostInstallResult(
                    host.Kind,
                    host.Id,
                    host.DisplayName,
                    Found: true,
                    host.InstallMethod,
                    InstallStatus.Manual,
                    configPath,
                    BackupPath: null,
                    $"Fix invalid TOML in {configPath}, then add [mcp_servers.subcore] pointing to {mcp.Command}.");
            }

            if (existingText is not null)
            {
                backupPath = NextBackupPath(configPath);
                File.Copy(configPath, backupPath);
            }

            WriteAtomic(configPath, updatedText);
        }

        var agentsChanged = false;
        var codexDir = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrEmpty(codexDir))
        {
            var agentsMdPath = Path.Combine(codexDir, "AGENTS.md");
            if (ModelRoutingCompiler.HasManagedOutput(models))
            {
                agentsChanged = T3CodeBundleSync.UpsertManagedBlock(agentsMdPath, PluginBundle.RulesAgentsMarkdown(models));
            }
            else if (!t3OwnsCodexAgentsMd)
            {
                agentsChanged = T3CodeBundleSync.StripManagedBlock(agentsMdPath);
            }
        }

        var status = tomlUpToDate && !agentsChanged
            ? InstallStatus.UpToDate
            : InstallStatus.Installed;

        return new HostInstallResult(
            host.Kind,
            host.Id,
            host.DisplayName,
            Found: true,
            host.InstallMethod,
            status,
            configPath,
            backupPath,
            Detail: null);
    }

    private static HostInstallResult InstallOpenCode(DetectedHost host, McpServerCommand mcp, ModelsConfig? models)
    {
        var configPath = host.TargetPath;
        const string containerKey = "mcp";

        JsonObject root;
        string? existingText = null;
        if (File.Exists(configPath))
        {
            existingText = File.ReadAllText(configPath, Utf8NoBom);
            try
            {
                if (JsonNode.Parse(existingText) is not JsonObject parsed)
                    return ManualJsonHost(host, mcp, containerKey);

                root = parsed;
            }
            catch (JsonException)
            {
                return ManualJsonHost(host, mcp, containerKey);
            }

            if (PluginBundle.OpenCodeHasServer(configPath, mcp)
                && PluginBundle.OpenCodeMatchesRouting(configPath, models))
            {
                return new HostInstallResult(
                    host.Kind,
                    host.Id,
                    host.DisplayName,
                    Found: true,
                    host.InstallMethod,
                    InstallStatus.UpToDate,
                    configPath,
                    BackupPath: null,
                    Detail: null);
            }
        }
        else
        {
            root = new JsonObject();
        }

        JsonObject servers;
        if (root[containerKey] is null)
        {
            servers = new JsonObject();
            root[containerKey] = servers;
        }
        else if (root[containerKey] is JsonObject existingServers)
        {
            servers = existingServers;
        }
        else
        {
            return ManualJsonHost(host, mcp, containerKey);
        }

        servers["subcore"] = PluginBundle.CreateOpenCodeServerNode(mcp);

        var expectedAgents = PluginBundle.BuildOpenCodeAgentsNode(models);
        if (expectedAgents is null)
        {
            if (root["agent"] is JsonObject existingAgents)
            {
                var toRemove = existingAgents
                    .Where(kv => kv.Key.StartsWith("subcore-", StringComparison.Ordinal))
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var key in toRemove)
                    existingAgents.Remove(key);
                if (existingAgents.Count == 0)
                    root.Remove("agent");
            }
        }
        else
        {
            JsonObject agentObj;
            if (root["agent"] is null)
            {
                agentObj = new JsonObject();
                root["agent"] = agentObj;
            }
            else if (root["agent"] is JsonObject existingAgents)
            {
                agentObj = existingAgents;
            }
            else
            {
                return ManualJsonHost(host, mcp, containerKey);
            }

            var staleKeys = agentObj
                .Where(kv => kv.Key.StartsWith("subcore-", StringComparison.Ordinal) && !expectedAgents.ContainsKey(kv.Key))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in staleKeys)
                agentObj.Remove(key);

            foreach (var (key, val) in expectedAgents)
                agentObj[key] = val!.DeepClone();
        }

        string? backupPath = null;
        if (existingText is not null)
        {
            backupPath = NextBackupPath(configPath);
            File.Copy(configPath, backupPath);
        }

        WriteAtomic(configPath, PluginBundle.Serialize(root));

        return new HostInstallResult(
            host.Kind,
            host.Id,
            host.DisplayName,
            Found: true,
            host.InstallMethod,
            InstallStatus.Installed,
            configPath,
            backupPath,
            Detail: null);
    }

    private static HostInstallResult InstallJsonConfigHost(
        DetectedHost host,
        McpServerCommand mcp,
        string containerKey,
        Func<string, McpServerCommand, bool> hasExpectedServer,
        Func<McpServerCommand, JsonObject> createServerNode,
        string? detail = null,
        InstallStatus? secondaryStatus = null)
    {
        var configPath = host.TargetPath;

        JsonObject root;
        string? existingText = null;
        if (File.Exists(configPath))
        {
            existingText = File.ReadAllText(configPath, Utf8NoBom);
            try
            {
                if (JsonNode.Parse(existingText) is not JsonObject parsed)
                {
                    return ManualJsonHost(host, mcp, containerKey);
                }

                root = parsed;
            }
            catch (JsonException)
            {
                return ManualJsonHost(host, mcp, containerKey);
            }

            if (hasExpectedServer(configPath, mcp))
            {
                var status = secondaryStatus is null or InstallStatus.UpToDate
                    ? InstallStatus.UpToDate
                    : InstallStatus.Installed;
                return new HostInstallResult(
                    host.Kind,
                    host.Id,
                    host.DisplayName,
                    Found: true,
                    host.InstallMethod,
                    status,
                    configPath,
                    BackupPath: null,
                    detail);
            }
        }
        else
        {
            root = new JsonObject();
        }

        JsonObject servers;
        if (root[containerKey] is null)
        {
            servers = new JsonObject();
            root[containerKey] = servers;
        }
        else if (root[containerKey] is JsonObject existingServers)
        {
            servers = existingServers;
        }
        else
        {
            return ManualJsonHost(host, mcp, containerKey);
        }

        string? backupPath = null;
        if (existingText is not null)
        {
            backupPath = NextBackupPath(configPath);
            File.Copy(configPath, backupPath);
        }

        servers["subcore"] = createServerNode(mcp);
        WriteAtomic(configPath, PluginBundle.Serialize(root));

        return new HostInstallResult(
            host.Kind,
            host.Id,
            host.DisplayName,
            Found: true,
            host.InstallMethod,
            InstallStatus.Installed,
            configPath,
            backupPath,
            detail);
    }

    private static HostInstallResult ManualJsonHost(DetectedHost host, McpServerCommand mcp, string containerKey)
    {
        return new HostInstallResult(
            host.Kind,
            host.Id,
            host.DisplayName,
            Found: true,
            host.InstallMethod,
            InstallStatus.Manual,
            host.TargetPath,
            BackupPath: null,
            $"Fix invalid JSON in {host.TargetPath}, then add {containerKey}.subcore pointing to {mcp.Command}.");
    }

    private static InstallStatus SyncDirectory(string dir, PluginLayout layout)
    {
        var relComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var expectedFiles = new HashSet<string>(
            layout.Files.Keys.Select(NormalizeRel),
            relComparer);
        var expectedDirs = new HashSet<string>(relComparer);
        foreach (var emptyDir in layout.EmptyDirs)
            AddDirAndParents(expectedDirs, NormalizeRel(emptyDir));
        foreach (var rel in expectedFiles)
        {
            var parent = Path.GetDirectoryName(rel);
            if (!string.IsNullOrEmpty(parent))
                AddDirAndParents(expectedDirs, parent);
        }

        T3CodeBundleSync.EnsureNotReparsePointTree(dir, expectedDirs);

        if (PluginBundle.Matches(dir, layout))
            return InstallStatus.UpToDate;

        Directory.CreateDirectory(dir);

        foreach (var (rel, content) in layout.Files)
        {
            var target = Path.Combine(dir, rel);
            WriteAtomic(target, content);
        }

        foreach (var emptyDir in layout.EmptyDirs)
            Directory.CreateDirectory(Path.Combine(dir, emptyDir));

        var (existingFiles, existingDirs) = T3CodeBundleSync.WalkWithoutFollowingReparsePoints(dir);
        foreach (var file in existingFiles)
        {
            var rel = NormalizeRel(Path.GetRelativePath(dir, file));
            if (!expectedFiles.Contains(rel))
                T3CodeBundleSync.DeleteFileClearingReadOnly(file);
        }

        var allDirs = existingDirs
            .OrderByDescending(d => d.Length)
            .ToList();
        foreach (var subDir in allDirs)
        {
            var rel = NormalizeRel(Path.GetRelativePath(dir, subDir));
            if (!expectedDirs.Contains(rel))
                T3CodeBundleSync.DeleteDirectoryClearingReadOnly(subDir);
        }

        return InstallStatus.Installed;
    }

    internal static string NextBackupPath(string path)
    {
        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        var candidate = $"{path}.bak.{stamp}";
        if (!File.Exists(candidate))
            return candidate;

        var counter = 1;
        while (File.Exists($"{candidate}.{counter}"))
            counter++;
        return $"{candidate}.{counter}";
    }

    internal static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = $"{path}.tmp.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmp, content, Utf8NoBom);
            const int maxMoveAttempts = 5;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < maxMoveAttempts)
                {
                    Thread.Sleep(15);
                }
            }
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private static string NormalizeRel(string rel) => rel.Replace('\\', '/').TrimEnd('/');

    private static void AddDirAndParents(HashSet<string> set, string relDir)
    {
        var current = NormalizeRel(relDir);
        while (!string.IsNullOrEmpty(current) && current != ".")
        {
            set.Add(current);
            current = Path.GetDirectoryName(current)?.Replace('\\', '/') ?? string.Empty;
        }
    }
}
