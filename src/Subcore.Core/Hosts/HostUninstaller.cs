using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

/// <summary>Cleanly removes Subcore host plugins, Claude Desktop MCP entry, and optionally user config.</summary>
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
            .Distinct(StringComparer.Ordinal);
        foreach (var dir in antigravityDirs)
            entries.Add(RemovePluginDir("antigravity-plugin", dir));

        var claudeCodeDirs = detected
            .Where(h => h.Kind is HostKind.ClaudeCode or HostKind.ClaudeDesktop)
            .Select(h => h.Kind == HostKind.ClaudeCode ? h.TargetPath : h.SecondaryTargetPath)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => NormalizeDir(p!))
            .Distinct(StringComparer.Ordinal);
        foreach (var dir in claudeCodeDirs)
            entries.Add(RemovePluginDir("claude-code-plugin", dir));

        var claudeDesktop = detected.FirstOrDefault(h => h.Kind == HostKind.ClaudeDesktop);
        if (claudeDesktop is not null)
            entries.Add(RemoveClaudeDesktopEntry(claudeDesktop.TargetPath));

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

    private static UninstallEntry RemoveClaudeDesktopEntry(string configPath)
    {
        const string target = "claude-desktop-mcp";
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
                    $"Fix invalid JSON in {configPath} and remove mcpServers.subcore manually.");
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
                $"Fix invalid JSON in {configPath} and remove mcpServers.subcore manually.");
        }

        if (root["mcpServers"] is not JsonObject servers || !servers.ContainsKey("subcore"))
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
