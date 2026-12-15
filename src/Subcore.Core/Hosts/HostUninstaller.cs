using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public static class HostUninstaller
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static IReadOnlyList<UninstallEntry> UninstallAll(
        HostEnvironment host,
        SubcoreConfig config,
        bool purge,
        SystemPaths? system = null)
    {
        var detected = HostDetector.DetectAll(host, config, system);
        var entries = new List<UninstallEntry>();

        var antigravityDirs = detected
            .Where(h => h.Kind is HostKind.AntigravityApp or HostKind.AntigravityCli)
            .Select(h => NormalizeDir(h.TargetPath))
            .Distinct(host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var dir in antigravityDirs)
            entries.Add(RemovePluginDir("antigravity-plugin", dir));

        var claudeCodeDirs = detected
            .Where(h => h.Kind is HostKind.ClaudeCode or HostKind.ClaudeDesktop)
            .Select(h => h.Kind == HostKind.ClaudeCode ? h.TargetPath : h.SecondaryTargetPath)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => NormalizeDir(p!))
            .Distinct(host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var dir in claudeCodeDirs)
            entries.Add(RemovePluginDir("claude-code-plugin", dir));

        var claudeDesktop = detected.FirstOrDefault(h => h.Kind == HostKind.ClaudeDesktop);
        if (claudeDesktop is not null)
            entries.Add(RemoveJsonServerEntry("claude-desktop-mcp", claudeDesktop.TargetPath, "mcpServers"));

        var codexCli = detected.FirstOrDefault(h => h.Kind == HostKind.CodexCli);
        if (codexCli is not null)
            entries.Add(RemoveCodexEntry(codexCli.TargetPath));

        var cursor = detected.FirstOrDefault(h => h.Kind == HostKind.Cursor);
        if (cursor is not null)
            entries.Add(RemoveJsonServerEntry("cursor-mcp", cursor.TargetPath, "mcpServers"));

        var openCode = detected.FirstOrDefault(h => h.Kind == HostKind.OpenCode);
        if (openCode is not null)
            entries.Add(RemoveOpenCodeEntry(openCode.TargetPath));

        var vsCode = detected.FirstOrDefault(h => h.Kind == HostKind.VsCode);
        if (vsCode is not null)
            entries.Add(RemoveJsonServerEntry("vscode-mcp", vsCode.TargetPath, "servers"));

        var t3Code = detected.FirstOrDefault(h => h.Kind == HostKind.T3Code);
        if (t3Code is not null)
        {
            entries.Add(RemoveJsonServerEntry("t3-code-mcp", t3Code.TargetPath, "mcpServers"));
            if (!string.IsNullOrWhiteSpace(t3Code.SecondaryTargetPath))
            {
                var bundleResult = T3CodeBundleSync.Remove(host, t3Code.SecondaryTargetPath);
                entries.Add(new UninstallEntry(
                    "t3-code-bundle",
                    t3Code.SecondaryTargetPath,
                    bundleResult.RemovedAny ? UninstallStatus.Removed : UninstallStatus.NotInstalled,
                    BackupPath: null,
                    Detail: bundleResult.RemovedAny
                        ? $"Removed {bundleResult.RemovedPaths.Count} Subcore skill/agent target(s)."
                        : null));
            }
        }

        if (purge)
            entries.Add(RemoveSubcoreConfig(SubcoreConfig.FilePath(host)));

        return entries;
    }

    private static UninstallEntry RemovePluginDir(string target, string dir)
    {
        if (!Directory.Exists(dir))
            return new UninstallEntry(target, dir, UninstallStatus.NotInstalled, BackupPath: null, Detail: null);

        Directory.Delete(dir, recursive: true);
        return new UninstallEntry(target, dir, UninstallStatus.Removed, BackupPath: null, Detail: null);
    }

    private static UninstallEntry RemoveCodexEntry(string configPath)
    {
        const string target = "codex-cli-mcp";
        var codexDir = Path.GetDirectoryName(configPath);
        var agentsStripped = !string.IsNullOrEmpty(codexDir)
            && T3CodeBundleSync.StripManagedBlock(Path.Combine(codexDir, "AGENTS.md"));

        if (!File.Exists(configPath))
        {
            if (agentsStripped
                && !string.IsNullOrEmpty(codexDir)
                && Directory.Exists(codexDir)
                && !Directory.EnumerateFileSystemEntries(codexDir).Any())
            {
                Directory.Delete(codexDir);
            }

            return new UninstallEntry(
                target,
                configPath,
                agentsStripped ? UninstallStatus.Removed : UninstallStatus.NotInstalled,
                BackupPath: null,
                Detail: null);
        }

        var existingText = File.ReadAllText(configPath, Utf8NoBom);
        var status = CodexToml.TryRemoveServer(existingText, out var updatedText);
        if (status == TomlRemoveStatus.NotFound)
        {
            return new UninstallEntry(
                target,
                configPath,
                agentsStripped ? UninstallStatus.Removed : UninstallStatus.NotInstalled,
                BackupPath: null,
                Detail: null);
        }

        if (status == TomlRemoveStatus.Malformed)
        {
            return new UninstallEntry(
                target,
                configPath,
                UninstallStatus.Manual,
                BackupPath: null,
                $"Fix invalid TOML in {configPath} and remove [mcp_servers.subcore] manually.");
        }

        var backupPath = HostInstaller.NextBackupPath(configPath);
        File.Copy(configPath, backupPath);

        HostInstaller.WriteAtomic(configPath, updatedText);
        return new UninstallEntry(target, configPath, UninstallStatus.Removed, backupPath, Detail: null);
    }

    private static UninstallEntry RemoveOpenCodeEntry(string configPath)
    {
        const string target = "opencode-mcp";
        if (!File.Exists(configPath))
            return new UninstallEntry(target, configPath, UninstallStatus.NotInstalled, BackupPath: null, Detail: null);

        JsonObject root;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(configPath, Utf8NoBom)) is not JsonObject parsed)
            {
                return new UninstallEntry(
                    target,
                    configPath,
                    UninstallStatus.Manual,
                    BackupPath: null,
                    $"Fix invalid JSON in {configPath} and remove mcp.subcore manually.");
            }

            root = parsed;
        }
        catch (JsonException)
        {
            return new UninstallEntry(
                target,
                configPath,
                UninstallStatus.Manual,
                BackupPath: null,
                $"Fix invalid JSON in {configPath} and remove mcp.subcore manually.");
        }

        var removedMcp = root["mcp"] is JsonObject servers && servers.Remove("subcore");
        var removedAgents = false;
        if (root["agent"] is JsonObject agentsObj)
        {
            var subcoreKeys = agentsObj
                .Where(kv => kv.Key.StartsWith("subcore-", StringComparison.Ordinal))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in subcoreKeys)
            {
                if (agentsObj.Remove(key))
                    removedAgents = true;
            }

            if (agentsObj.Count == 0)
                root.Remove("agent");
        }

        if (!removedMcp && !removedAgents)
            return new UninstallEntry(target, configPath, UninstallStatus.NotInstalled, BackupPath: null, Detail: null);

        var backupPath = HostInstaller.NextBackupPath(configPath);
        File.Copy(configPath, backupPath);

        HostInstaller.WriteAtomic(configPath, PluginBundle.Serialize(root));

        return new UninstallEntry(target, configPath, UninstallStatus.Removed, backupPath, Detail: null);
    }

    private static UninstallEntry RemoveJsonServerEntry(string target, string configPath, string containerKey)
    {
        if (!File.Exists(configPath))
            return new UninstallEntry(target, configPath, UninstallStatus.NotInstalled, BackupPath: null, Detail: null);

        JsonObject root;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(configPath, Utf8NoBom)) is not JsonObject parsed)
            {
                return new UninstallEntry(
                    target,
                    configPath,
                    UninstallStatus.Manual,
                    BackupPath: null,
                    $"Fix invalid JSON in {configPath} and remove {containerKey}.subcore manually.");
            }

            root = parsed;
        }
        catch (JsonException)
        {
            return new UninstallEntry(
                target,
                configPath,
                UninstallStatus.Manual,
                BackupPath: null,
                $"Fix invalid JSON in {configPath} and remove {containerKey}.subcore manually.");
        }

        if (root[containerKey] is not JsonObject servers || !servers.ContainsKey("subcore"))
            return new UninstallEntry(target, configPath, UninstallStatus.NotInstalled, BackupPath: null, Detail: null);

        var backupPath = HostInstaller.NextBackupPath(configPath);
        File.Copy(configPath, backupPath);

        servers.Remove("subcore");
        HostInstaller.WriteAtomic(configPath, PluginBundle.Serialize(root));

        return new UninstallEntry(target, configPath, UninstallStatus.Removed, backupPath, Detail: null);
    }

    private static UninstallEntry RemoveSubcoreConfig(string configPath)
    {
        const string target = "subcore-config";
        if (!File.Exists(configPath))
            return new UninstallEntry(target, configPath, UninstallStatus.NotInstalled, BackupPath: null, Detail: null);

        File.Delete(configPath);
        var parentDir = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrEmpty(parentDir) &&
            Directory.Exists(parentDir) &&
            !Directory.EnumerateFileSystemEntries(parentDir).Any())
        {
            Directory.Delete(parentDir);
        }

        return new UninstallEntry(target, configPath, UninstallStatus.Removed, BackupPath: null, Detail: null);
    }

    private static string NormalizeDir(string dir) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
}
