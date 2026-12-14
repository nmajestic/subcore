using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

/// <summary>Installs native Subcore plugins and safe Claude Desktop MCP configuration.</summary>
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
        var synced = new Dictionary<string, InstallStatus>(StringComparer.Ordinal);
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
                        var status = SyncCached(synced, item.TargetPath, PluginBundle.ClaudeCode(mcp));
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

                case HostKind.AntigravityApp:
                case HostKind.AntigravityCli:
                    {
                        var status = SyncCached(synced, item.TargetPath, PluginBundle.Antigravity(mcp));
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
                        var codeTabStatus = SyncCached(synced, item.SecondaryTargetPath!, PluginBundle.ClaudeCode(mcp));
                        results.Add(InstallClaudeDesktop(item, mcp, codeTabStatus));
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

    private static HostInstallResult InstallClaudeDesktop(
        DetectedHost host,
        McpServerCommand mcp,
        InstallStatus codeTabStatus)
    {
        const string detail = "Code tab uses native plugin; Chat tab uses claude_desktop_config.json (inspect/launch + MCP Prompts).";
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
                    return ManualClaudeDesktop(host, mcp);
                }

                root = parsed;
            }
            catch (JsonException)
            {
                return ManualClaudeDesktop(host, mcp);
            }

            if (PluginBundle.ClaudeDesktopHasServer(configPath, mcp))
            {
                var status = codeTabStatus == InstallStatus.UpToDate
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
        if (root["mcpServers"] is null)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }
        else if (root["mcpServers"] is JsonObject existingServers)
        {
            servers = existingServers;
        }
        else
        {
            return ManualClaudeDesktop(host, mcp);
        }

        string? backupPath = null;
        if (existingText is not null)
        {
            backupPath = NextBackupPath(configPath);
            File.Copy(configPath, backupPath);
        }

        servers["subcore"] = PluginBundle.CreateServerNode(mcp);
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

    private static HostInstallResult ManualClaudeDesktop(DetectedHost host, McpServerCommand mcp)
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
            $"Fix invalid JSON in {host.TargetPath}, then add mcpServers.subcore pointing to {mcp.Command}.");
    }

    private static InstallStatus SyncDirectory(string dir, PluginLayout layout)
    {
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

        var expectedFiles = new HashSet<string>(
            layout.Files.Keys.Select(NormalizeRel),
            StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var rel = NormalizeRel(Path.GetRelativePath(dir, file));
            if (!expectedFiles.Contains(rel))
                File.Delete(file);
        }

        var expectedDirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var emptyDir in layout.EmptyDirs)
            AddDirAndParents(expectedDirs, NormalizeRel(emptyDir));
        foreach (var rel in expectedFiles)
        {
            var parent = Path.GetDirectoryName(rel);
            if (!string.IsNullOrEmpty(parent))
                AddDirAndParents(expectedDirs, parent);
        }

        var allDirs = Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
            .OrderByDescending(d => d.Length)
            .ToList();
        foreach (var subDir in allDirs)
        {
            var rel = NormalizeRel(Path.GetRelativePath(dir, subDir));
            if (!expectedDirs.Contains(rel))
                Directory.Delete(subDir, recursive: true);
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
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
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
