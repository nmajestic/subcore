using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

/// <summary>Reads, validates, and builds T3 Code <c>settings.json</c> MCP entries and conflict diagnostics.</summary>
public static class T3CodeSettings
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string ResolveBaseDir(HostEnvironment host)
    {
        var envHome = host.Variable("T3CODE_HOME");
        if (!string.IsNullOrWhiteSpace(envHome))
            return host.FullPath(envHome, host.Home);

        return Path.Combine(host.Home, ".t3");
    }

    public static string ResolveBaseDir(HostEnvironment host, string? settingsPath)
    {
        if (!string.IsNullOrWhiteSpace(settingsPath))
        {
            var comparison = host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var full = Path.GetFullPath(settingsPath);
            if (string.Equals(Path.GetFileName(full), "settings.json", comparison))
            {
                var userdataDir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(userdataDir) &&
                    string.Equals(Path.GetFileName(userdataDir), "userdata", comparison))
                {
                    var baseDir = Path.GetDirectoryName(userdataDir);
                    if (!string.IsNullOrEmpty(baseDir))
                        return baseDir;
                }
            }
        }

        return ResolveBaseDir(host);
    }

    public static bool CanManageSettings(string settingsPath)
    {
        if (!File.Exists(settingsPath))
            return true;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(settingsPath, Utf8NoBom)) is not JsonObject root)
                return false;

            return root["mcpServers"] is null or JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static JsonObject CreateServerNode(McpServerCommand mcp)
    {
        var args = new JsonArray();
        foreach (var arg in mcp.Args)
            args.Add(arg);

        return new JsonObject
        {
            ["enabled"] = true,
            ["transport"] = new JsonObject
            {
                ["type"] = "stdio",
                ["command"] = mcp.Command,
                ["args"] = args,
                ["env"] = new JsonArray(),
            },
        };
    }

    public static (McpServerCommand? Command, bool Disabled, bool DisabledByAgentList, bool IsCanonical) TryReadServer(string settingsPath)
    {
        if (!File.Exists(settingsPath))
            return (null, false, false, false);

        JsonObject root;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(settingsPath, Utf8NoBom)) is not JsonObject parsed)
                return (null, false, false, false);

            root = parsed;
        }
        catch (JsonException)
        {
            return (null, false, false, false);
        }
        catch (IOException)
        {
            return (null, false, false, false);
        }

        var disabledByAgentList = false;
        if (root["disabledAgentMcpServers"] is JsonArray disabledList)
        {
            foreach (var item in disabledList)
            {
                if (item is JsonValue val &&
                    val.TryGetValue<string>(out var name) &&
                    string.Equals(name, "subcore", StringComparison.Ordinal))
                {
                    disabledByAgentList = true;
                    break;
                }
            }
        }

        if (root["mcpServers"] is not JsonObject servers ||
            servers["subcore"] is not JsonObject entry)
        {
            return (null, false, disabledByAgentList, false);
        }

        var disabled = entry["enabled"] is JsonValue enabledVal &&
            enabledVal.TryGetValue<bool>(out var enabled) &&
            !enabled;

        if (entry["transport"] is JsonObject transport)
        {
            if (transport["type"] is not JsonValue typeVal ||
                !typeVal.TryGetValue<string>(out var transportType) ||
                !string.Equals(transportType, "stdio", StringComparison.Ordinal))
            {
                return (null, disabled, disabledByAgentList, false);
            }

            if (transport["command"] is not JsonValue cmdVal ||
                !cmdVal.TryGetValue<string>(out var command) ||
                string.IsNullOrWhiteSpace(command))
            {
                return (null, disabled, disabledByAgentList, false);
            }

            var args = ReadArgs(transport["args"]);
            if (args is null)
                return (null, disabled, disabledByAgentList, false);

            var isCanonical = transport["env"] is JsonArray;
            return (new McpServerCommand(command, args), disabled, disabledByAgentList, isCanonical);
        }

        if (entry["command"] is JsonValue flatCmdVal &&
            flatCmdVal.TryGetValue<string>(out var flatCommand) &&
            !string.IsNullOrWhiteSpace(flatCommand))
        {
            var args = ReadArgs(entry["args"]);
            if (args is null)
                return (null, disabled, disabledByAgentList, false);

            return (new McpServerCommand(flatCommand, args), disabled, disabledByAgentList, IsCanonical: false);
        }

        return (null, disabled, disabledByAgentList, false);
    }

    public static bool HasCanonicalServer(string settingsPath, McpServerCommand expected) =>
        HasCanonicalServer(settingsPath, expected, OperatingSystem.IsWindows());

    public static bool HasCanonicalServer(string settingsPath, McpServerCommand expected, bool isWindows)
    {
        var (cmd, disabled, _, isCanonical) = TryReadServer(settingsPath);
        if (!isCanonical || disabled || cmd is null)
            return false;

        var commandMatches = isWindows
            ? string.Equals(NormalizeWindowsCommand(cmd.Command), NormalizeWindowsCommand(expected.Command), StringComparison.OrdinalIgnoreCase)
            : string.Equals(cmd.Command, expected.Command, StringComparison.Ordinal);

        return commandMatches &&
            cmd.Args.SequenceEqual(expected.Args, StringComparer.Ordinal);
    }

    private static string NormalizeWindowsCommand(string command) =>
        command.Replace('/', '\\');

    public static IReadOnlyList<string> FindDuplicateSources(
        HostEnvironment host,
        IReadOnlyList<DetectedHost> detected,
        string? t3SettingsPath)
    {
        var conflicts = new List<string>();

        if (!string.IsNullOrWhiteSpace(t3SettingsPath))
        {
            var (_, _, disabledByAgentList, _) = TryReadServer(t3SettingsPath);
            if (disabledByAgentList)
            {
                conflicts.Add(
                    $"disabledAgentMcpServers in {t3SettingsPath} contains \"subcore\" (blocks subcore in claudeAgent via deniedMcpServers)");
            }
        }

        var claudeCode = detected.FirstOrDefault(h => h.Kind == HostKind.ClaudeCode && h.Found);
        var claudePluginDir = claudeCode?.TargetPath ?? Path.Combine(host.Home, ".claude", "skills", "subcore");
        var claudeMcpJson = Path.Combine(claudePluginDir, ".mcp.json");
        if (File.Exists(claudeMcpJson) &&
            PluginBundle.TryReadRegisteredServer(claudeMcpJson) is not null)
        {
            conflicts.Add(
                $"{claudeMcpJson} also registers subcore alongside T3 Code settings.json (claudeAgent loads both)");
        }

        var claudeJsonPath = Path.Combine(host.Home, ".claude.json");
        if (File.Exists(claudeJsonPath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(claudeJsonPath, Utf8NoBom)) is JsonObject claudeRoot)
                {
                    if (claudeRoot["mcpServers"] is JsonObject userServers && userServers.ContainsKey("subcore"))
                    {
                        conflicts.Add(
                            $"{claudeJsonPath} (mcpServers.subcore) also registers subcore (claudeAgent loads both)");
                    }

                    if (claudeRoot["projects"] is JsonObject projects)
                    {
                        foreach (var (projectPath, projectNode) in projects)
                        {
                            if (projectNode is JsonObject projectObj &&
                                projectObj["mcpServers"] is JsonObject projectServers &&
                                projectServers.ContainsKey("subcore"))
                            {
                                conflicts.Add(
                                    $"{claudeJsonPath} (projects.{projectPath}.mcpServers.subcore) also registers subcore (claudeAgent loads both)");
                            }
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
            }
        }

        return conflicts;
    }

    private static List<string>? ReadArgs(JsonNode? argsNode)
    {
        var args = new List<string>();
        if (argsNode is null)
            return args;

        if (argsNode is not JsonArray arr)
            return null;

        foreach (var item in arr)
        {
            if (item is not JsonValue argVal || !argVal.TryGetValue<string>(out var arg))
                return null;
            args.Add(arg);
        }

        return args;
    }
}
