using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Core.Hosts;

public sealed record PluginLayout(IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> EmptyDirs);

/// <summary>Generates and verifies native plugin layouts for Antigravity, Claude Code, and Claude Desktop.</summary>
public static class PluginBundle
{
    private static readonly JsonSerializerOptions WriteJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static PluginLayout Antigravity(McpServerCommand mcp)
    {
        var manifest = Serialize(new JsonObject
        {
            ["$schema"] = "https://antigravity.google/schemas/v1/plugin.json",
            ["name"] = "subcore",
            ["displayName"] = "Subcore",
            ["version"] = SubcoreVersion.Current,
            ["description"] = "RimWorld 1.7 modding toolkit: build, deploy, launch, and inspect game logs.",
            ["suggestedPrompts"] = new JsonArray("Deploy and launch the current mod and report any errors"),
        });

        var mcpConfig = Serialize(new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["subcore"] = CreateServerNode(mcp),
            },
        });

        const string agentsMd = """
            # Subcore

            Subcore RimWorld 1.7 modding tools.

            ## Routing

            - Build, test, deploy, launch, or diagnose mod errors: use the `loop` skill (`subcore_dev`, `subcore_status`, `subcore_log`).
            - Quick deploy + launch + error report: `/test` command.
            - Inspect or update paths and profiles: `subcore_config` or `subcore_status`.

            ## Rules

            - Read `subcore_log` summary first; pass `entry_id` only for items needing a full stack.
            - Poll long operations with `subcore_status(op_id, wait_seconds=15)` instead of tight loops.

            """;

        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["plugin.json"] = manifest,
            ["mcp_config.json"] = mcpConfig,
            ["rules/AGENTS.md"] = agentsMd.Replace("\r\n", "\n", StringComparison.Ordinal),
        };

        return new PluginLayout(files, ["skills", "agents"]);
    }

    public static PluginLayout ClaudeCode(McpServerCommand mcp)
    {
        var manifest = Serialize(new JsonObject
        {
            ["$schema"] = "https://anthropic.com/claude-code/plugin.schema.json",
            ["name"] = "subcore",
            ["version"] = SubcoreVersion.Current,
            ["description"] = "RimWorld 1.7 modding toolkit: build, deploy, launch, and inspect game logs.",
            ["author"] = new JsonObject
            {
                ["name"] = "Subcore",
            },
        });

        var mcpJson = Serialize(new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["subcore"] = CreateServerNode(mcp),
            },
        });

        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [".claude-plugin/plugin.json"] = manifest,
            [".mcp.json"] = mcpJson,
        };

        return new PluginLayout(files, ["skills"]);
    }

    public static JsonObject CreateServerNode(McpServerCommand mcp)
    {
        var args = new JsonArray();
        foreach (var arg in mcp.Args)
            args.Add(arg);

        return new JsonObject
        {
            ["command"] = mcp.Command,
            ["args"] = args,
        };
    }

    public static bool Matches(string directory, PluginLayout expected)
    {
        if (!Directory.Exists(directory))
            return false;

        foreach (var (rel, content) in expected.Files)
        {
            var full = Path.Combine(directory, rel);
            if (!File.Exists(full))
                return false;
            if (!string.Equals(File.ReadAllText(full, Utf8NoBom), content, StringComparison.Ordinal))
                return false;
        }

        var expectedDirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var emptyDir in expected.EmptyDirs)
        {
            var norm = NormalizeRel(emptyDir);
            if (!Directory.Exists(Path.Combine(directory, norm)))
                return false;
            AddDirAndParents(expectedDirs, norm);
        }

        foreach (var rel in expected.Files.Keys)
        {
            var parent = Path.GetDirectoryName(NormalizeRel(rel));
            if (!string.IsNullOrEmpty(parent))
                AddDirAndParents(expectedDirs, parent);
        }

        var expectedFiles = new HashSet<string>(expected.Files.Keys.Select(NormalizeRel), StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var rel = NormalizeRel(Path.GetRelativePath(directory, file));
            if (!expectedFiles.Contains(rel))
                return false;
        }

        foreach (var dir in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories))
        {
            var rel = NormalizeRel(Path.GetRelativePath(directory, dir));
            if (!expectedDirs.Contains(rel))
                return false;
        }

        return true;
    }

    public static bool ClaudeDesktopHasServer(string configPath, McpServerCommand expected)
    {
        if (!File.Exists(configPath))
            return false;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(configPath, Utf8NoBom)) is not JsonObject root)
                return false;
            if (root["mcpServers"] is not JsonObject servers)
                return false;
            if (servers["subcore"] is not JsonObject subcore)
                return false;

            var command = subcore["command"]?.GetValue<string>();
            if (!string.Equals(command, expected.Command, StringComparison.Ordinal))
                return false;

            if (subcore["args"] is null)
                return expected.Args.Count == 0;
            if (subcore["args"] is not JsonArray args || args.Count != expected.Args.Count)
                return false;

            for (var i = 0; i < expected.Args.Count; i++)
            {
                if (!string.Equals(args[i]?.GetValue<string>(), expected.Args[i], StringComparison.Ordinal))
                    return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    internal static string Serialize(JsonNode node) => node.ToJsonString(WriteJson).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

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
