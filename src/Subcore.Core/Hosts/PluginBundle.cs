using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Core.Hosts;

public sealed record PluginLayout(IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> EmptyDirs);

/// <summary>Generates and verifies native plugin layouts and host MCP configurations.</summary>
public static class PluginBundle
{
    private static readonly JsonSerializerOptions WriteJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private enum SkillMode
    {
        AgentOnly,
        Unified,
        UserOnly,
    }

    private sealed record SkillSpec(
        string Name,
        string Description,
        SkillMode Mode,
        string[] References,
        bool StandaloneSkillFile = false);

    private sealed record AgentSpec(
        string Name,
        string Description,
        string[] McpTools,
        string[]? ClaudeFileTools = null,
        bool ReadOnly = true);

    private static readonly SkillSpec[] Skills =
    [
        new(
            "loop",
            "Use when testing a RimWorld 1.7 mod, building, deploying, launching RimWorld, or when a mod throws errors, fails to load, or crashes in a test game.",
            SkillMode.AgentOnly,
            ["dev-loop.md"]),
        new(
            "source",
            "Use when exploring RimWorld 1.7 C# code, asking how RimWorld decides or implements a mechanic, tracing callers, field reads/writes, overrides, subtypes, or inspecting a vanilla method or def field's C# usage.",
            SkillMode.AgentOnly,
            ["rimworld-entrypoints.md"]),
        new(
            "defs",
            "Use when creating, inspecting, explaining, or validating RimWorld 1.7 XML defs, checking valid def fields or C# field usage, finding vanilla def templates, or checking def references.",
            SkillMode.AgentOnly,
            ["defs-guide.md"]),
        new(
            "patches",
            "Use when modifying existing vanilla, DLC, or mod RimWorld 1.7 XML defs using XPath PatchOperations, writing Patches/*.xml files, or dry-running and testing XML patches before deployment.",
            SkillMode.AgentOnly,
            ["xpath-patches.md"]),
        new(
            "harmony",
            "Use when writing, reviewing, checking, or debugging Harmony 3.0 C# patches or transpilers for RimWorld 1.7, inspecting method IL, generating patch skeletons, or checking mod patch conflicts.",
            SkillMode.AgentOnly,
            ["harmony3-patterns.md", "transpilers-and-perf.md"]),
        new(
            "live",
            "Use when inspecting or manipulating a running RimWorld 1.7 instance via Subcore Link, reading live game state, triggering in-game actions, or capturing live screenshots.",
            SkillMode.AgentOnly,
            []),
        new(
            "ui",
            "Use when building RimWorld 1.7 IMGUI windows, MainTabWindow tabs, Mod.DoSettingsWindowContents settings dialogs, or inspecting UI layout and scroll views.",
            SkillMode.AgentOnly,
            ["ui-patterns.md"]),
        new(
            "rendering",
            "Use when working with RimWorld 1.7 Waylith and Vulkan rendering, PawnRenderNode, Graphic subclasses, shaders, materials, or visual render captures.",
            SkillMode.AgentOnly,
            ["waylith-rendering.md"]),
        new(
            "storyteller",
            "Use when creating or tuning RimWorld 1.7 StorytellerDef, StorytellerCompProperties, IncidentDef, IncidentWorker, threat points, or colony event pacing.",
            SkillMode.AgentOnly,
            ["storyteller-comps.md"]),
        new(
            "world",
            "Use when building RimWorld 1.7 WorldGenStep, GenStep map generation, FactionDef, WorldObject, or seeded world-level generation.",
            SkillMode.AgentOnly,
            []),
        new(
            "quests",
            "Use when authoring RimWorld 1.7 QuestScriptDef, QuestNode, Slate variables, QuestPart, or LordJob/LordToil group AI state machines.",
            SkillMode.AgentOnly,
            []),
        new(
            "comps",
            "Use when implementing RimWorld 1.7 ThingComp, HediffComp, MapComponent, GameComponent, or WorldComponent lifecycle hooks and CompProperties.",
            SkillMode.AgentOnly,
            []),
        new(
            "jobs",
            "Use when writing RimWorld 1.7 JobDef, WorkGiver, JobDriver, Toil sequences, ThinkNode, or pawn reservation and haul/work behaviors.",
            SkillMode.AgentOnly,
            []),
        new(
            "localization",
            "Use when adding or validating RimWorld 1.7 translations under Languages/, Keyed strings, DefInjected XML, or GrammarResolver rules.",
            SkillMode.AgentOnly,
            []),
        new(
            "saving",
            "Use when persisting RimWorld 1.7 mod state with IExposable, ExposeData, Scribe_Values, Scribe_References, Scribe_Collections, or debugging save/load errors.",
            SkillMode.AgentOnly,
            []),
        new(
            "performance",
            "Use when profiling or optimizing RimWorld 1.7 mod TPS, tick budgets, per-tick allocations, caching, or diagnosing colony lag.",
            SkillMode.AgentOnly,
            []),
        new(
            "test",
            "Deploy and launch the current RimWorld 1.7 mod in an isolated test game and report its errors. Use when asked to test a mod, run /test, or verify mod changes in-game.",
            SkillMode.Unified,
            [],
            StandaloneSkillFile: true),
        new(
            "scenario",
            "Use when creating, running, or debugging deterministic seeded RimWorld 1.7 YAML/JSON test scenarios under Scenarios/ or running /scenario.",
            SkillMode.Unified,
            ["scenario-format.md"]),
        new(
            "new",
            "Use when scaffolding a new RimWorld 1.7 mod repository from a template or running /new.",
            SkillMode.Unified,
            []),
        new(
            "docs",
            "Use when authoring, checking, or syncing Starlight mod documentation under docs/ or running /docs.",
            SkillMode.Unified,
            ["starlight-docs-spec.md"]),
        new(
            "migrate",
            "Use when analyzing or migrating a RimWorld mod across game builds and version updates or running /migrate.",
            SkillMode.Unified,
            []),
        new(
            "tutorial",
            "Use when guiding a beginner through building, validating, and spawning their first RimWorld 1.7 mod or running /tutorial.",
            SkillMode.Unified,
            ["first-mod-walkthrough.md"]),
        new(
            "adopt",
            "Standardize an existing RimWorld mod repository onto RimWorld 1.7 and Subcore conventions on a subcore/adopt branch. Invoke explicitly via /adopt.",
            SkillMode.UserOnly,
            []),
        new(
            "publish",
            "Run pre-flight checks, dry-run release packaging, and prepare a Steam Workshop release. Invoke explicitly via /publish.",
            SkillMode.UserOnly,
            []),
    ];

    private static readonly AgentSpec[] Agents =
    [
        new(
            "navigator",
            "Read-only RimWorld 1.7 C# codebase navigator. Use to answer how vanilla implements a mechanic, trace callers/overrides, or inspect target IL.",
            ["subcore_src", "subcore_harmony"]),
        new(
            "researcher",
            "Read-only RimWorld 1.7 XML def and field researcher. Use to find vanilla def templates, check ParentName inheritance, or trace how C# reads def fields.",
            ["subcore_def", "subcore_src"]),
        new(
            "reviewer",
            "Read-only RimWorld 1.7 Harmony 3.0 patch and cross-mod conflict reviewer. Use to audit Harmony patches, transpilers, and installed mod conflicts.",
            ["subcore_harmony", "subcore_src", "subcore_link_read"]),
        new(
            "triager",
            "Read-only RimWorld 1.7 test, log, and live crash triager. Use to pinpoint root causes and failing symbols from failed runs, logs, or live status.",
            ["subcore_log", "subcore_status", "subcore_src", "subcore_link_read"]),
        new(
            "runner",
            "Scenario-scoped RimWorld 1.7 test author and runner. Use to write and execute deterministic seeded scenarios and report pass/fail and metrics.",
            ["subcore_scenario", "subcore_link_read", "subcore_log"],
            ["Read", "Write", "Edit"],
            ReadOnly: false),
        new(
            "migrator",
            "RimWorld update impact analyst and optional single-mod migration fixer. Use to run cross-build impact reports and optional scoped migration fixes.",
            ["subcore_diff", "subcore_verify", "subcore_harmony"],
            ["Read", "Edit"],
            ReadOnly: false),
        new(
            "publisher",
            "Read-only RimWorld 1.7 release pre-flight auditor. Use to verify mod lint, About.xml, Preview.png, and docs readiness before release.",
            ["subcore_verify"]),
    ];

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
        };

        AddSkillsAndAgents(files, isAntigravity: true);

        return new PluginLayout(files, []);
    }

    public static PluginLayout ClaudeCode(McpServerCommand mcp, bool includeMcpConfig = true)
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

        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [".claude-plugin/plugin.json"] = manifest,
            ["rules/AGENTS.md"] = ReadResource("Subcore.Plugin.rules.AGENTS.md"),
        };

        if (includeMcpConfig)
        {
            files[".mcp.json"] = Serialize(new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    ["subcore"] = CreateServerNode(mcp),
                },
            });
        }

        AddSkillsAndAgents(files, isAntigravity: false);

        return new PluginLayout(files, []);
    }

    public static string RulesAgentsMarkdown() => ReadResource("Subcore.Plugin.rules.AGENTS.md");

    public static PluginLayout T3CodePortableBundle()
    {
        var manifest = Serialize(new JsonObject
        {
            ["name"] = "subcore",
            ["version"] = SubcoreVersion.Current,
            ["skills"] = new JsonArray(Skills.Select(s => JsonValue.Create(s.Name)).ToArray<JsonNode?>()),
            ["agents"] = new JsonArray(Agents.Select(a => JsonValue.Create(a.Name)).ToArray<JsonNode?>()),
        });

        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["manifest.json"] = manifest,
            ["rules/AGENTS.md"] = RulesAgentsMarkdown(),
        };

        AddSkillsAndAgents(files, isAntigravity: false);

        return new PluginLayout(files, []);
    }

    public static IReadOnlyDictionary<string, PluginLayout> T3CodeNamedSkillLayouts(bool isAntigravity)
    {
        var layouts = new Dictionary<string, PluginLayout>(StringComparer.Ordinal);
        foreach (var skill in Skills)
        {
            var named = $"subcore-{skill.Name}";
            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["SKILL.md"] = BuildNamedSkillContent(skill, named, isAntigravity),
            };

            foreach (var reference in skill.References)
            {
                files[$"references/{reference}"] =
                    ReadResource($"Subcore.Plugin.skills.{skill.Name}.references.{reference}");
            }

            layouts[named] = new PluginLayout(files, []);
        }

        return layouts;
    }

    public static IReadOnlyDictionary<string, string> T3CodeClaudeAgentFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var agent in Agents)
        {
            var named = $"subcore-{agent.Name}";
            var frontmatter = BuildT3ClaudeAgentFrontmatter(agent, named);
            var body = ReadResource($"Subcore.Plugin.agents.{agent.Name}.body.md");
            files[$"{named}.md"] = BuildSkill(frontmatter, body);
        }

        return files;
    }

    public static string GenericMcpJson(McpServerCommand mcp) => Serialize(new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            ["subcore"] = CreateServerNode(mcp),
        },
    });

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

    public static JsonObject CreateOpenCodeServerNode(McpServerCommand mcp)
    {
        var command = new JsonArray { mcp.Command };
        foreach (var arg in mcp.Args)
            command.Add(arg);

        return new JsonObject
        {
            ["type"] = "local",
            ["command"] = command,
            ["enabled"] = true,
        };
    }

    public static JsonObject CreateVsCodeServerNode(McpServerCommand mcp)
    {
        var args = new JsonArray();
        foreach (var arg in mcp.Args)
            args.Add(arg);

        return new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = mcp.Command,
            ["args"] = args,
        };
    }

    public static bool Matches(string directory, PluginLayout expected)
    {
        if (T3CodeBundleSync.IsReparsePoint(directory) || !Directory.Exists(directory))
            return false;

        foreach (var (rel, content) in expected.Files)
        {
            var full = Path.Combine(directory, rel);
            if (!File.Exists(full))
                return false;
            if (!string.Equals(File.ReadAllText(full, Utf8NoBom), content, StringComparison.Ordinal))
                return false;
        }

        var relComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var expectedDirs = new HashSet<string>(relComparer);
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

        var expectedFiles = new HashSet<string>(expected.Files.Keys.Select(NormalizeRel), relComparer);
        var (existingFiles, existingDirs) = T3CodeBundleSync.WalkWithoutFollowingReparsePoints(directory);
        foreach (var file in existingFiles)
        {
            var rel = NormalizeRel(Path.GetRelativePath(directory, file));
            if (!expectedFiles.Contains(rel))
                return false;
        }

        foreach (var dir in existingDirs)
        {
            if (T3CodeBundleSync.IsReparsePoint(dir))
                return false;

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

    public static bool ClaudeDesktopHasServer(string configPath, McpServerCommand expected) =>
        HasStandardMcpServer(configPath, expected);

    public static bool HasStandardMcpServer(string configPath, McpServerCommand expected)
    {
        var registered = TryReadRegisteredServer(configPath);
        return registered is not null
            && string.Equals(registered.Command, expected.Command, StringComparison.Ordinal)
            && registered.Args.SequenceEqual(expected.Args, StringComparer.Ordinal);
    }

    public static (McpServerCommand? Command, bool Disabled) TryReadOpenCodeServer(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            return (null, false);

        try
        {
            if (JsonNode.Parse(File.ReadAllText(jsonPath, Utf8NoBom)) is not JsonObject root)
                return (null, false);
            if (root["mcp"] is not JsonObject mcp)
                return (null, false);
            if (mcp["subcore"] is not JsonObject subcore)
                return (null, false);

            var type = subcore["type"]?.GetValue<string>();
            if (!string.Equals(type, "local", StringComparison.Ordinal))
                return (null, false);

            if (subcore["command"] is not JsonArray commandArray || commandArray.Count == 0)
                return (null, false);

            var parts = new List<string>(commandArray.Count);
            foreach (var item in commandArray)
            {
                if (item is null)
                    return (null, false);
                parts.Add(item.GetValue<string>());
            }

            if (string.IsNullOrWhiteSpace(parts[0]))
                return (null, false);

            var disabled = subcore["enabled"] is JsonValue enabledVal
                && enabledVal.TryGetValue<bool>(out var enabled)
                && !enabled;

            return (new McpServerCommand(parts[0], parts.Skip(1).ToList()), disabled);
        }
        catch (JsonException)
        {
            return (null, false);
        }
        catch (InvalidOperationException)
        {
            return (null, false);
        }
    }

    public static bool OpenCodeHasServer(string configPath, McpServerCommand expected)
    {
        var (registered, disabled) = TryReadOpenCodeServer(configPath);
        return registered is not null
            && !disabled
            && string.Equals(registered.Command, expected.Command, StringComparison.Ordinal)
            && registered.Args.SequenceEqual(expected.Args, StringComparer.Ordinal);
    }

    public static McpServerCommand? TryReadVsCodeServer(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            return null;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(jsonPath, Utf8NoBom)) is not JsonObject root)
                return null;
            if (root["servers"] is not JsonObject servers)
                return null;
            if (servers["subcore"] is not JsonObject subcore)
                return null;

            if (subcore["type"] is not null)
            {
                var type = subcore["type"]!.GetValue<string>();
                if (!string.Equals(type, "stdio", StringComparison.Ordinal))
                    return null;
            }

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

    public static bool VsCodeHasServer(string configPath, McpServerCommand expected)
    {
        if (!File.Exists(configPath))
            return false;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(configPath, Utf8NoBom)) is not JsonObject root)
                return false;
            if (root["servers"] is not JsonObject servers || servers["subcore"] is not JsonObject subcore)
                return false;
            if (!string.Equals(subcore["type"]?.GetValue<string>(), "stdio", StringComparison.Ordinal))
                return false;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var registered = TryReadVsCodeServer(configPath);
        return registered is not null
            && string.Equals(registered.Command, expected.Command, StringComparison.Ordinal)
            && registered.Args.SequenceEqual(expected.Args, StringComparer.Ordinal);
    }

    public static (McpServerCommand? Command, bool Disabled) TryReadCodexServer(string configPath)
    {
        var info = CodexToml.TryReadServerFromFile(configPath);
        return (info.Command, info.Disabled);
    }

    public static bool CodexHasServer(string configPath, McpServerCommand expected) =>
        CodexToml.HasServer(configPath, expected);

    internal static string Serialize(JsonNode node) => node.ToJsonString(WriteJson).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    private static void AddSkillsAndAgents(Dictionary<string, string> files, bool isAntigravity)
    {
        foreach (var skill in Skills)
        {
            if (skill.StandaloneSkillFile)
            {
                files[$"skills/{skill.Name}/SKILL.md"] = ReadResource($"Subcore.Plugin.skills.{skill.Name}.SKILL.md");
            }
            else
            {
                var frontmatter = BuildSkillFrontmatter(skill, isAntigravity);
                var body = ReadResource($"Subcore.Plugin.skills.{skill.Name}.body.md");
                files[$"skills/{skill.Name}/SKILL.md"] = BuildSkill(frontmatter, body);
            }

            foreach (var reference in skill.References)
            {
                files[$"skills/{skill.Name}/references/{reference}"] =
                    ReadResource($"Subcore.Plugin.skills.{skill.Name}.references.{reference}");
            }
        }

        foreach (var agent in Agents)
        {
            var frontmatter = BuildAgentFrontmatter(agent, isAntigravity);
            var body = ReadResource($"Subcore.Plugin.agents.{agent.Name}.body.md");
            files[$"agents/{agent.Name}.md"] = BuildSkill(frontmatter, body);
        }
    }

    private static string BuildNamedSkillContent(SkillSpec skill, string named, bool isAntigravity)
    {
        if (skill.StandaloneSkillFile)
        {
            var raw = ReadResource($"Subcore.Plugin.skills.{skill.Name}.SKILL.md");
            var oldNameLine = $"name: {skill.Name}\n";
            var idx = raw.IndexOf(oldNameLine, StringComparison.Ordinal);
            if (idx < 0)
                throw new InvalidOperationException($"Standalone skill '{skill.Name}' is missing '{oldNameLine.TrimEnd()}'.");
            return string.Concat(raw.AsSpan(0, idx), $"name: {named}\n", raw.AsSpan(idx + oldNameLine.Length));
        }

        var frontmatter = BuildSkillFrontmatter(skill, isAntigravity, named);
        var body = ReadResource($"Subcore.Plugin.skills.{skill.Name}.body.md");
        return BuildSkill(frontmatter, body);
    }

    private static string BuildSkillFrontmatter(SkillSpec skill, bool isAntigravity, string? nameOverride = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("name: ").AppendLine(nameOverride ?? skill.Name);
        sb.AppendLine("description: >-");
        sb.Append("  ").AppendLine(skill.Description);

        switch (skill.Mode)
        {
            case SkillMode.AgentOnly:
                sb.AppendLine(isAntigravity ? "disable-slash-command: true" : "user-invocable: false");
                break;
            case SkillMode.UserOnly:
                sb.AppendLine("disable-model-invocation: true");
                break;
            case SkillMode.Unified:
                break;
        }

        sb.Append("---");
        return sb.ToString();
    }

    private static string BuildT3ClaudeAgentFrontmatter(AgentSpec agent, string named)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("name: ").AppendLine(named);
        sb.AppendLine("description: >-");
        sb.Append("  ").AppendLine(agent.Description);

        var claudeTools = agent.McpTools.Select(t => $"mcp__subcore__{t}");
        if (agent.ClaudeFileTools is { Length: > 0 })
            claudeTools = claudeTools.Concat(agent.ClaudeFileTools);

        sb.Append("tools: ").AppendLine(string.Join(", ", claudeTools));
        if (agent.ReadOnly)
        {
            sb.AppendLine("disallowedTools: Write, Edit, MultiEdit, Bash");
            sb.AppendLine("permissionMode: plan");
        }

        sb.Append("---");
        return sb.ToString();
    }

    private static string BuildAgentFrontmatter(AgentSpec agent, bool isAntigravity)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("name: ").AppendLine(agent.Name);
        sb.AppendLine("description: >-");
        sb.Append("  ").AppendLine(agent.Description);

        if (isAntigravity)
        {
            sb.AppendLine("subagent: true");
            sb.AppendLine("mainAgent: false");
            sb.AppendLine("tools:");
            foreach (var tool in agent.McpTools)
                sb.Append("  - ").AppendLine(tool);
        }
        else
        {
            var claudeTools = agent.McpTools.SelectMany(t => new[]
            {
                $"mcp__subcore__{t}",
                $"mcp__plugin_subcore_subcore__{t}",
            });
            if (agent.ClaudeFileTools is { Length: > 0 })
                claudeTools = claudeTools.Concat(agent.ClaudeFileTools);

            sb.Append("tools: ").AppendLine(string.Join(", ", claudeTools));
            if (agent.ReadOnly)
            {
                sb.AppendLine("disallowedTools: Write, Edit, MultiEdit, Bash");
                sb.AppendLine("permissionMode: plan");
            }
        }

        sb.Append("---");
        return sb.ToString();
    }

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
