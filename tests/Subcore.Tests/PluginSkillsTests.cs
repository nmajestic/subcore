using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Mcp;
using Subcore.Mcp.Prompts;

namespace Subcore.Tests;

public class PluginSkillsTests
{
    private static readonly string[] AgentOnlySkills =
    [
        "loop", "source", "defs", "patches", "harmony", "live", "ui", "rendering", "textures",
        "storyteller", "world", "quests", "comps", "jobs", "localization", "saving", "performance",
    ];

    private static readonly string[] UnifiedSkills =
    [
        "test", "scenario", "new", "docs", "migrate", "tutorial",
    ];

    private static readonly string[] UserOnlySkills =
    [
        "adopt", "publish",
    ];

    private static readonly string[] AllSkills = [.. AgentOnlySkills, .. UnifiedSkills, .. UserOnlySkills];

    private static readonly string[] ReadOnlyAgents =
    [
        "architect", "navigator", "researcher", "reviewer", "triager", "publisher",
    ];

    private static readonly string[] MutatingAgents =
    [
        "implementer", "designer", "artist", "runner", "migrator",
    ];

    private static readonly string[] AllAgents = [.. ReadOnlyAgents, .. MutatingAgents];

    private static readonly string[] SkillReferenceFiles =
    [
        "skills/defs/references/defs-guide.md",
        "skills/docs/references/starlight-docs-spec.md",
        "skills/harmony/references/harmony3-patterns.md",
        "skills/harmony/references/transpilers-and-perf.md",
        "skills/loop/references/dev-loop.md",
        "skills/patches/references/xpath-patches.md",
        "skills/rendering/references/waylith-rendering.md",
        "skills/scenario/references/scenario-format.md",
        "skills/source/references/rimworld-entrypoints.md",
        "skills/storyteller/references/storyteller-comps.md",
        "skills/tutorial/references/first-mod-walkthrough.md",
        "skills/textures/references/building-shapes.md",
        "skills/textures/references/effect-shapes.md",
        "skills/textures/references/storyteller-art.md",
        "skills/textures/references/storyteller-figure.md",
        "skills/textures/references/icon-shapes.md",
        "skills/textures/references/pawn-shapes.md",
        "skills/textures/references/icon-style.md",
        "skills/textures/references/item-shapes.md",
        "skills/textures/references/map-style.md",
        "skills/textures/references/pawn-style.md",
        "skills/textures/references/rimworld-textures.md",
        "skills/textures/references/svg-recipes.md",
        "skills/textures/references/vanilla-style.md",
        "skills/ui/references/ui-patterns.md",
    ];

    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-plugin-skills-").FullName;
        _home = Path.Combine(_root, "home");
        _configHome = Path.Combine(_home, ".config");
        _sysRoot = Path.Combine(_root, "sys");
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_configHome);
        Directory.CreateDirectory(_sysRoot);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    [Test]
    public void Antigravity_and_claude_code_bundles_include_all_25_skills_references_and_11_agents()
    {
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var ag = PluginBundle.Antigravity(mcp);
        var cc = PluginBundle.ClaudeCode(mcp);

        var expectedSharedFiles = AllSkills
            .Select(s => $"skills/{s}/SKILL.md")
            .Concat(SkillReferenceFiles)
            .Concat(AllAgents.Select(a => $"agents/{a}.md"))
            .ToArray();

        var expectedAgFiles = new[] { "plugin.json", "mcp_config.json", "rules/AGENTS.md" }
            .Concat(expectedSharedFiles)
            .ToArray();

        var expectedCcFiles = new[] { ".claude-plugin/plugin.json", ".mcp.json", "rules/AGENTS.md" }
            .Concat(expectedSharedFiles)
            .ToArray();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(AllSkills.Length, Is.EqualTo(25));
            Assert.That(AllAgents.Length, Is.EqualTo(11));
            Assert.That(AllSkills.Intersect(AllAgents, StringComparer.Ordinal), Is.Empty);

            foreach (var name in AllSkills.Concat(AllAgents))
                Assert.That(Regex.IsMatch(name, "^[a-z]+$"), Is.True, $"Invalid name '{name}'");

            Assert.That(ag.Files.Keys, Is.EquivalentTo(expectedAgFiles));
            Assert.That(ag.EmptyDirs, Is.Empty);

            Assert.That(cc.Files.Keys, Is.EquivalentTo(expectedCcFiles));
            Assert.That(cc.EmptyDirs, Is.Empty);
            Assert.That(cc.Files.ContainsKey("CLAUDE.md"), Is.False);
            Assert.That(cc.Files.ContainsKey("rules/AGENTS.md"), Is.True);
            Assert.That(cc.Files["rules/AGENTS.md"], Is.EqualTo(ag.Files["rules/AGENTS.md"]));

            foreach (var skill in AgentOnlySkills)
            {
                var agSkill = ag.Files[$"skills/{skill}/SKILL.md"];
                var ccSkill = cc.Files[$"skills/{skill}/SKILL.md"];
                Assert.That(agSkill, Does.StartWith($"---\nname: {skill}\n"));
                Assert.That(agSkill, Does.Contain("disable-slash-command: true\n---"));
                Assert.That(agSkill, Does.Not.Contain("user-invocable:"));
                Assert.That(agSkill, Does.Not.Contain("disable-model-invocation:"));

                Assert.That(ccSkill, Does.StartWith($"---\nname: {skill}\n"));
                Assert.That(ccSkill, Does.Contain("user-invocable: false\n---"));
                Assert.That(ccSkill, Does.Not.Contain("disable-slash-command:"));
                Assert.That(ccSkill, Does.Not.Contain("disable-model-invocation:"));
            }

            foreach (var skill in UnifiedSkills)
            {
                var agSkill = ag.Files[$"skills/{skill}/SKILL.md"];
                var ccSkill = cc.Files[$"skills/{skill}/SKILL.md"];
                Assert.That(agSkill, Does.StartWith($"---\nname: {skill}\n"));
                Assert.That(agSkill, Does.Not.Contain("disable-slash-command:"));
                Assert.That(agSkill, Does.Not.Contain("user-invocable:"));
                Assert.That(agSkill, Does.Not.Contain("disable-model-invocation:"));

                Assert.That(ccSkill, Does.StartWith($"---\nname: {skill}\n"));
                Assert.That(ccSkill, Does.Not.Contain("disable-slash-command:"));
                Assert.That(ccSkill, Does.Not.Contain("user-invocable:"));
                Assert.That(ccSkill, Does.Not.Contain("disable-model-invocation:"));
            }

            foreach (var skill in UserOnlySkills)
            {
                var agSkill = ag.Files[$"skills/{skill}/SKILL.md"];
                var ccSkill = cc.Files[$"skills/{skill}/SKILL.md"];
                Assert.That(agSkill, Does.StartWith($"---\nname: {skill}\n"));
                Assert.That(agSkill, Does.Contain("disable-model-invocation: true\n---"));
                Assert.That(agSkill, Does.Not.Contain("disable-slash-command:"));
                Assert.That(agSkill, Does.Not.Contain("user-invocable:"));

                Assert.That(ccSkill, Does.StartWith($"---\nname: {skill}\n"));
                Assert.That(ccSkill, Does.Contain("disable-model-invocation: true\n---"));
                Assert.That(ccSkill, Does.Not.Contain("disable-slash-command:"));
                Assert.That(ccSkill, Does.Not.Contain("user-invocable:"));
            }

            foreach (var refPath in SkillReferenceFiles)
                Assert.That(ag.Files[refPath], Is.EqualTo(cc.Files[refPath]));

            foreach (var skill in AllSkills)
            {
                var content = ag.Files[$"skills/{skill}/SKILL.md"];
                var body = ExtractBody(content);
                var lineCount = body.TrimEnd('\n').Split('\n').Length;
                Assert.That(lineCount, Is.LessThan(45), $"Skill '{skill}' body has {lineCount} lines");
                Assert.That(body, Does.Not.Contain("Claude"));
                Assert.That(body, Does.Not.Contain("Antigravity"));
                Assert.That(body, Does.Not.Contain("~/.claude"));
                Assert.That(body, Does.Not.Contain("~/.gemini"));
            }

            foreach (var agent in AllAgents)
            {
                var agAgent = ag.Files[$"agents/{agent}.md"];
                Assert.That(agAgent, Does.StartWith($"---\nname: {agent}\n"));
                Assert.That(agAgent, Does.Contain("subagent: true\n"));
                Assert.That(agAgent, Does.Contain("mainAgent: false\n"));
                Assert.That(agAgent, Does.Contain("tools:\n"));

                var ccAgent = cc.Files[$"agents/{agent}.md"];
                Assert.That(ccAgent, Does.StartWith($"---\nname: {agent}\n"));
                Assert.That(ccAgent, Does.Contain("tools: mcp__subcore__"));
                Assert.That(ccAgent, Does.Contain("mcp__plugin_subcore_subcore__"));
                var toolsLine = ccAgent.Split('\n').Single(l => l.StartsWith("tools: ", StringComparison.Ordinal));
                var toolEntries = toolsLine["tools: ".Length..].Split(", ", StringSplitOptions.RemoveEmptyEntries);
                var standaloneTools = toolEntries
                    .Where(t => t.StartsWith("mcp__subcore__", StringComparison.Ordinal))
                    .Select(t => t["mcp__subcore__".Length..])
                    .ToArray();
                var pluginTools = toolEntries
                    .Where(t => t.StartsWith("mcp__plugin_subcore_subcore__", StringComparison.Ordinal))
                    .Select(t => t["mcp__plugin_subcore_subcore__".Length..])
                    .ToArray();
                Assert.That(standaloneTools, Is.Not.Empty);
                Assert.That(pluginTools, Is.EquivalentTo(standaloneTools));
            }

            foreach (var agent in ReadOnlyAgents)
            {
                var ccAgent = cc.Files[$"agents/{agent}.md"];
                Assert.That(ccAgent, Does.Contain("disallowedTools: Write, Edit, MultiEdit, Bash\n"));
                Assert.That(ccAgent, Does.Contain("permissionMode: plan\n"));
            }

            foreach (var agent in MutatingAgents)
            {
                var ccAgent = cc.Files[$"agents/{agent}.md"];
                Assert.That(ccAgent, Does.Not.Contain("disallowedTools:"));
                Assert.That(ccAgent, Does.Not.Contain("permissionMode:"));
            }

            Assert.That(ag.Files["skills/loop/SKILL.md"], Does.Contain("Use when testing a RimWorld 1.7 mod"));
            Assert.That(ag.Files["skills/loop/SKILL.md"], Does.Contain("./references/dev-loop.md"));
            Assert.That(ag.Files["skills/source/SKILL.md"], Does.Contain("how RimWorld decides"));
            Assert.That(ag.Files["skills/source/SKILL.md"], Does.Contain("./references/rimworld-entrypoints.md"));
            Assert.That(ag.Files["skills/defs/SKILL.md"], Does.Contain("XML defs"));
            Assert.That(ag.Files["skills/defs/SKILL.md"], Does.Contain("./references/defs-guide.md"));
            Assert.That(ag.Files["skills/patches/SKILL.md"], Does.Contain("XPath PatchOperations"));
            Assert.That(ag.Files["skills/patches/SKILL.md"], Does.Contain("./references/xpath-patches.md"));
            Assert.That(ag.Files["skills/harmony/SKILL.md"], Does.Contain("Harmony 3.0 C# patches"));
            Assert.That(ag.Files["skills/harmony/SKILL.md"], Does.Contain("./references/harmony3-patterns.md"));
            Assert.That(ag.Files["skills/harmony/SKILL.md"], Does.Contain("./references/transpilers-and-perf.md"));

            var agentsMd = ag.Files["rules/AGENTS.md"];
            Assert.That(agentsMd.TrimEnd('\n').Split('\n').Length, Is.LessThan(55));
            Assert.That(agentsMd, Does.Contain("subcore_status(op_id, wait_seconds=15)"));
            Assert.That(agentsMd, Does.Contain("`source` skill (`subcore_src`)"));
            Assert.That(agentsMd, Does.Contain("`defs` skill (`subcore_def`)"));
            Assert.That(agentsMd, Does.Contain("`patches` skill (`subcore_verify`)"));
            Assert.That(agentsMd, Does.Contain("`harmony` skill (`subcore_harmony`)"));
            Assert.That(agentsMd, Does.Contain("`textures`"));
            foreach (var cmd in new[] { "/test", "/scenario", "/new", "/adopt", "/docs", "/migrate", "/publish", "/tutorial" })
                Assert.That(agentsMd, Does.Contain(cmd));
            foreach (var agent in AllAgents)
                Assert.That(agentsMd, Does.Contain($"`{agent}`"));

            Assert.That(SubcoreServer.Instructions, Does.Contain("`source`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`subcore_src`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`defs`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`subcore_def`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`patches`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`subcore_verify`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`harmony`"));
            Assert.That(SubcoreServer.Instructions, Does.Contain("`subcore_harmony`"));
            Assert.That(Encoding.UTF8.GetByteCount(SubcoreServer.Instructions), Is.LessThan(1024));

            var promptText = new SubcorePrompts().Test();
            var testSkill = ag.Files["skills/test/SKILL.md"];
            Assert.That(promptText, Does.Contain("subcore_dev(action=\"deploy\", launch=true)"));
            Assert.That(testSkill, Does.Contain("subcore_dev(action=\"deploy\", launch=true)"));
            Assert.That(promptText, Does.Contain("subcore_status(op_id=..., wait_seconds=15)"));
            Assert.That(testSkill, Does.Contain("subcore_status(op_id=..., wait_seconds=15)"));
            Assert.That(promptText, Does.Contain("subcore_log"));
            Assert.That(testSkill, Does.Contain("subcore_log"));
        }
    }

    [Test]
    public void Install_writes_skills_and_remains_idempotent()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));

        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());

        var agDir = Path.Combine(_home, ".gemini", "config", "plugins", "subcore");
        var ccDir = Path.Combine(_home, ".claude", "skills", "subcore");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.Where(r => r.Found).All(r => r.Status == InstallStatus.Installed), Is.True);
            Assert.That(second.Where(r => r.Found).All(r => r.Status == InstallStatus.UpToDate), Is.True);

            Assert.That(File.Exists(Path.Combine(agDir, "rules", "AGENTS.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "rules", "AGENTS.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "CLAUDE.md")), Is.False);

            foreach (var skill in AllSkills)
            {
                Assert.That(File.Exists(Path.Combine(agDir, "skills", skill, "SKILL.md")), Is.True, $"Missing AG skill {skill}");
                Assert.That(File.Exists(Path.Combine(ccDir, "skills", skill, "SKILL.md")), Is.True, $"Missing CC skill {skill}");
            }

            foreach (var refPath in SkillReferenceFiles)
            {
                Assert.That(File.Exists(Path.Combine(agDir, refPath)), Is.True, $"Missing AG ref {refPath}");
                Assert.That(File.Exists(Path.Combine(ccDir, refPath)), Is.True, $"Missing CC ref {refPath}");
            }

            foreach (var agent in AllAgents)
            {
                Assert.That(File.Exists(Path.Combine(agDir, "agents", $"{agent}.md")), Is.True, $"Missing AG agent {agent}");
                Assert.That(File.Exists(Path.Combine(ccDir, "agents", $"{agent}.md")), Is.True, $"Missing CC agent {agent}");
            }
        }
    }

    [Test]
    public void Generated_antigravity_plugin_passes_agy_strict_validation()
    {
        var agyPath = FindOnPath("agy");
        if (agyPath is null)
            Assert.Ignore("agy not installed");

        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());

        var pluginDir = Path.Combine(_home, ".gemini", "config", "plugins", "subcore");
        var (exitCode, output) = RunCli(agyPath!, ["plugin", "validate", "--strict", pluginDir]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(output, Does.Contain("Validation passed"));
        }

        var routedConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon" },
                    ["hydrogen"] = new() { Provider = "antigravity", Model = "gemini-4-hydrogen" },
                    ["fast_ag"] = new() { Provider = "antigravity", Tier = "fast" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "neon", Effort = "xhigh" },
                    ["implementer"] = new() { Use = "hydrogen", Effort = "medium" },
                    ["navigator"] = new() { Use = "fast_ag" },
                    ["publisher"] = new() { Provider = "antigravity", Tier = "inherit" },
                },
            },
        };
        HostInstaller.InstallAll(Host(), routedConfig, mcp, FakeSystem());
        var (routedExitCode, routedOutput) = RunCli(agyPath!, ["plugin", "validate", "--strict", pluginDir]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(routedExitCode, Is.EqualTo(0), routedOutput);
            Assert.That(routedOutput, Does.Contain("Validation passed"));
        }
    }

    [Test]
    public void Generated_claude_code_plugin_passes_claude_strict_validation()
    {
        var claudePath = FindOnPath("claude");
        if (claudePath is null)
            Assert.Ignore("claude not installed");

        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());

        var pluginDir = Path.Combine(_home, ".claude", "skills", "subcore");
        var (exitCode, output) = RunCli(claudePath!, ["plugin", "validate", "--strict", pluginDir]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(output, Does.Contain("Validation passed"));
        }

        var routedConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Model = "anthropic/claude-opus-4-6", Effort = "xhigh" },
                    ["implementer"] = new() { Provider = "claude", Tier = "balanced", Effort = "medium" },
                    ["navigator"] = new() { Provider = "claude", Tier = "fast" },
                },
            },
        };
        HostInstaller.InstallAll(Host(), routedConfig, mcp, FakeSystem());
        var (routedExitCode, routedOutput) = RunCli(claudePath!, ["plugin", "validate", "--strict", pluginDir]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(routedExitCode, Is.EqualTo(0), routedOutput);
            Assert.That(routedOutput, Does.Contain("Validation passed"));
        }
    }

    private HostEnvironment Host() =>
        new(_home, name => name == "XDG_CONFIG_HOME" ? _configHome : null);

    private SystemPaths FakeSystem() => new(
        PathDirs: [Path.Combine(_sysRoot, "usr", "local", "bin"), Path.Combine(_sysRoot, "usr", "bin")],
        ApplicationDirs:
        [
            Path.Combine(_sysRoot, "usr", "share", "applications"),
            Path.Combine(_sysRoot, "usr", "local", "share", "applications"),
            Path.Combine(_home, ".local", "share", "applications"),
        ],
        OptDir: Path.Combine(_sysRoot, "opt"),
        UsrBinDir: Path.Combine(_sysRoot, "usr", "bin"),
        UsrLocalBinDir: Path.Combine(_sysRoot, "usr", "local", "bin"),
        UsrLibDir: Path.Combine(_sysRoot, "usr", "lib"),
        UsrShareDocDir: Path.Combine(_sysRoot, "usr", "share", "doc"),
        UsrShareLicensesDir: Path.Combine(_sysRoot, "usr", "share", "licenses"),
        EtcDir: Path.Combine(_sysRoot, "etc"));

    private static string TouchFile(string path, string content = "")
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
        return path;
    }

    private static string? FindOnPath(string binary)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, binary);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static (int ExitCode, string Output) RunCli(string executable, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start {executable}");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr);
    }

    private static string ExtractBody(string markdown)
    {
        var idx = markdown.IndexOf("\n---\n", StringComparison.Ordinal);
        return idx >= 0 ? markdown[(idx + 5)..].TrimStart('\n') : markdown;
    }
}
