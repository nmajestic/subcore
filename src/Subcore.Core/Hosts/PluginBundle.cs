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

    private const string AntigravityLoopFrontmatter = """
        ---
        name: loop
        description: >-
          Use when testing a RimWorld 1.7 mod, building, deploying, launching RimWorld,
          or when a mod throws errors, fails to load, or crashes in a test game.
        disable-slash-command: true
        ---
        """;

    private const string ClaudeCodeLoopFrontmatter = """
        ---
        name: loop
        description: >-
          Use when testing a RimWorld 1.7 mod, building, deploying, launching RimWorld,
          or when a mod throws errors, fails to load, or crashes in a test game.
        user-invocable: false
        ---
        """;

    private const string AntigravitySourceFrontmatter = """
        ---
        name: source
        description: >-
          Use when exploring RimWorld 1.7 C# code, asking how RimWorld decides or implements
          a mechanic, tracing callers, field reads/writes, overrides, subtypes, or inspecting
          a vanilla method or def field's C# usage.
        disable-slash-command: true
        ---
        """;

    private const string ClaudeCodeSourceFrontmatter = """
        ---
        name: source
        description: >-
          Use when exploring RimWorld 1.7 C# code, asking how RimWorld decides or implements
          a mechanic, tracing callers, field reads/writes, overrides, subtypes, or inspecting
          a vanilla method or def field's C# usage.
        user-invocable: false
        ---
        """;

    private const string AntigravityDefsFrontmatter = """
        ---
        name: defs
        description: >-
          Use when creating, inspecting, explaining, or validating RimWorld 1.7 XML defs,
          checking valid def fields or C# field usage, finding vanilla def templates, or
          checking def references.
        disable-slash-command: true
        ---
        """;

    private const string ClaudeCodeDefsFrontmatter = """
        ---
        name: defs
        description: >-
          Use when creating, inspecting, explaining, or validating RimWorld 1.7 XML defs,
          checking valid def fields or C# field usage, finding vanilla def templates, or
          checking def references.
        user-invocable: false
        ---
        """;

    private const string AntigravityPatchesFrontmatter = """
        ---
        name: patches
        description: >-
          Use when modifying existing vanilla, DLC, or mod RimWorld 1.7 XML defs using
          XPath PatchOperations, writing Patches/*.xml files, or dry-running and testing
          XML patches before deployment.
        disable-slash-command: true
        ---
        """;

    private const string ClaudeCodePatchesFrontmatter = """
        ---
        name: patches
        description: >-
          Use when modifying existing vanilla, DLC, or mod RimWorld 1.7 XML defs using
          XPath PatchOperations, writing Patches/*.xml files, or dry-running and testing
          XML patches before deployment.
        user-invocable: false
        ---
        """;

    private const string AntigravityHarmonyFrontmatter = """
        ---
        name: harmony
        description: >-
          Use when writing, reviewing, checking, or debugging Harmony 3.0 C# patches or transpilers
          for RimWorld 1.7, inspecting method IL, generating patch skeletons, or checking mod patch conflicts.
        disable-slash-command: true
        ---
        """;

    private const string ClaudeCodeHarmonyFrontmatter = """
        ---
        name: harmony
        description: >-
          Use when writing, reviewing, checking, or debugging Harmony 3.0 C# patches or transpilers
          for RimWorld 1.7, inspecting method IL, generating patch skeletons, or checking mod patch conflicts.
        user-invocable: false
        ---
        """;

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

        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["plugin.json"] = manifest,
            ["mcp_config.json"] = mcpConfig,
            ["rules/AGENTS.md"] = ReadResource("Subcore.Plugin.rules.AGENTS.md"),
            ["skills/defs/SKILL.md"] = BuildSkill(AntigravityDefsFrontmatter, ReadResource("Subcore.Plugin.skills.defs.body.md")),
            ["skills/defs/references/defs-guide.md"] = ReadResource("Subcore.Plugin.skills.defs.references.defs-guide.md"),
            ["skills/harmony/SKILL.md"] = BuildSkill(AntigravityHarmonyFrontmatter, ReadResource("Subcore.Plugin.skills.harmony.body.md")),
            ["skills/harmony/references/harmony3-patterns.md"] = ReadResource("Subcore.Plugin.skills.harmony.references.harmony3-patterns.md"),
            ["skills/harmony/references/transpilers-and-perf.md"] = ReadResource("Subcore.Plugin.skills.harmony.references.transpilers-and-perf.md"),
            ["skills/loop/SKILL.md"] = BuildSkill(AntigravityLoopFrontmatter, ReadResource("Subcore.Plugin.skills.loop.body.md")),
            ["skills/loop/references/dev-loop.md"] = ReadResource("Subcore.Plugin.skills.loop.references.dev-loop.md"),
            ["skills/patches/SKILL.md"] = BuildSkill(AntigravityPatchesFrontmatter, ReadResource("Subcore.Plugin.skills.patches.body.md")),
            ["skills/patches/references/xpath-patches.md"] = ReadResource("Subcore.Plugin.skills.patches.references.xpath-patches.md"),
            ["skills/source/SKILL.md"] = BuildSkill(AntigravitySourceFrontmatter, ReadResource("Subcore.Plugin.skills.source.body.md")),
            ["skills/source/references/rimworld-entrypoints.md"] = ReadResource("Subcore.Plugin.skills.source.references.rimworld-entrypoints.md"),
            ["skills/test/SKILL.md"] = ReadResource("Subcore.Plugin.skills.test.SKILL.md"),
        };

        return new PluginLayout(files, ["agents"]);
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
            ["skills/defs/SKILL.md"] = BuildSkill(ClaudeCodeDefsFrontmatter, ReadResource("Subcore.Plugin.skills.defs.body.md")),
            ["skills/defs/references/defs-guide.md"] = ReadResource("Subcore.Plugin.skills.defs.references.defs-guide.md"),
            ["skills/harmony/SKILL.md"] = BuildSkill(ClaudeCodeHarmonyFrontmatter, ReadResource("Subcore.Plugin.skills.harmony.body.md")),
            ["skills/harmony/references/harmony3-patterns.md"] = ReadResource("Subcore.Plugin.skills.harmony.references.harmony3-patterns.md"),
            ["skills/harmony/references/transpilers-and-perf.md"] = ReadResource("Subcore.Plugin.skills.harmony.references.transpilers-and-perf.md"),
            ["skills/loop/SKILL.md"] = BuildSkill(ClaudeCodeLoopFrontmatter, ReadResource("Subcore.Plugin.skills.loop.body.md")),
            ["skills/loop/references/dev-loop.md"] = ReadResource("Subcore.Plugin.skills.loop.references.dev-loop.md"),
            ["skills/patches/SKILL.md"] = BuildSkill(ClaudeCodePatchesFrontmatter, ReadResource("Subcore.Plugin.skills.patches.body.md")),
            ["skills/patches/references/xpath-patches.md"] = ReadResource("Subcore.Plugin.skills.patches.references.xpath-patches.md"),
            ["skills/source/SKILL.md"] = BuildSkill(ClaudeCodeSourceFrontmatter, ReadResource("Subcore.Plugin.skills.source.body.md")),
            ["skills/source/references/rimworld-entrypoints.md"] = ReadResource("Subcore.Plugin.skills.source.references.rimworld-entrypoints.md"),
            ["skills/test/SKILL.md"] = ReadResource("Subcore.Plugin.skills.test.SKILL.md"),
        };

        return new PluginLayout(files, []);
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

    public static McpServerCommand? TryReadRegisteredServer(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            return null;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(jsonPath, Utf8NoBom)) is not JsonObject root)
                return null;
            if (root["mcpServers"] is not JsonObject servers)
                return null;
            if (servers["subcore"] is not JsonObject subcore)
                return null;

            var command = subcore["command"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(command))
                return null;

            var argsNode = subcore["args"];
            if (argsNode is null)
                return new McpServerCommand(command, []);
            if (argsNode is not JsonArray argsArray)
                return null;

            var args = new List<string>(argsArray.Count);
            foreach (var item in argsArray)
            {
                if (item is null)
                    return null;
                args.Add(item.GetValue<string>());
            }

            return new McpServerCommand(command, args);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static bool ClaudeDesktopHasServer(string configPath, McpServerCommand expected)
    {
        var registered = TryReadRegisteredServer(configPath);
        return registered is not null
            && string.Equals(registered.Command, expected.Command, StringComparison.Ordinal)
            && registered.Args.SequenceEqual(expected.Args, StringComparer.Ordinal);
    }

    internal static string Serialize(JsonNode node) => node.ToJsonString(WriteJson).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    private static string BuildSkill(string frontmatter, string body) =>
        frontmatter.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n\n" + body;

    private static string ReadResource(string logicalName)
    {
        var assembly = typeof(PluginBundle).Assembly;
        using var stream = assembly.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Missing embedded plugin resource: {logicalName}");
        using var reader = new StreamReader(stream, Utf8NoBom);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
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
