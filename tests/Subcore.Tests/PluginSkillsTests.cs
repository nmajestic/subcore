using System.Diagnostics;
using System.Text;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Mcp;
using Subcore.Mcp.Prompts;

namespace Subcore.Tests;

public class PluginSkillsTests
{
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
    public void Antigravity_and_claude_code_bundles_include_loop_test_skills_and_references()
    {
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var ag = PluginBundle.Antigravity(mcp);
        var cc = PluginBundle.ClaudeCode(mcp);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ag.Files.Keys, Is.EquivalentTo(new[]
            {
                "plugin.json",
                "mcp_config.json",
                "rules/AGENTS.md",
                "skills/defs/SKILL.md",
                "skills/defs/references/defs-guide.md",
                "skills/harmony/SKILL.md",
                "skills/harmony/references/harmony3-patterns.md",
                "skills/harmony/references/transpilers-and-perf.md",
                "skills/loop/SKILL.md",
                "skills/loop/references/dev-loop.md",
                "skills/patches/SKILL.md",
                "skills/patches/references/xpath-patches.md",
                "skills/source/SKILL.md",
                "skills/source/references/rimworld-entrypoints.md",
                "skills/test/SKILL.md",
            }));
            Assert.That(ag.EmptyDirs, Is.EquivalentTo(new[] { "agents" }));

            Assert.That(cc.Files.Keys, Is.EquivalentTo(new[]
            {
                ".claude-plugin/plugin.json",
                ".mcp.json",
                "skills/defs/SKILL.md",
                "skills/defs/references/defs-guide.md",
                "skills/harmony/SKILL.md",
                "skills/harmony/references/harmony3-patterns.md",
                "skills/harmony/references/transpilers-and-perf.md",
                "skills/loop/SKILL.md",
                "skills/loop/references/dev-loop.md",
                "skills/patches/SKILL.md",
                "skills/patches/references/xpath-patches.md",
                "skills/source/SKILL.md",
                "skills/source/references/rimworld-entrypoints.md",
                "skills/test/SKILL.md",
            }));
            Assert.That(cc.EmptyDirs, Is.Empty);
            Assert.That(cc.Files.ContainsKey("CLAUDE.md"), Is.False);
            Assert.That(cc.Files.ContainsKey("rules/AGENTS.md"), Is.False);

            var agLoop = ag.Files["skills/loop/SKILL.md"];
            Assert.That(agLoop, Does.StartWith("---\nname: loop\n"));
            Assert.That(agLoop, Does.Contain("Use when testing a RimWorld 1.7 mod"));
            Assert.That(agLoop, Does.Contain("disable-slash-command: true\n---"));
            Assert.That(agLoop, Does.Not.Contain("user-invocable:"));
            Assert.That(agLoop, Does.Contain("./references/dev-loop.md"));

            var ccLoop = cc.Files["skills/loop/SKILL.md"];
            Assert.That(ccLoop, Does.StartWith("---\nname: loop\n"));
            Assert.That(ccLoop, Does.Contain("Use when testing a RimWorld 1.7 mod"));
            Assert.That(ccLoop, Does.Contain("user-invocable: false\n---"));
            Assert.That(ccLoop, Does.Not.Contain("disable-slash-command:"));
            Assert.That(ccLoop, Does.Contain("./references/dev-loop.md"));

            Assert.That(ag.Files["skills/loop/references/dev-loop.md"], Is.EqualTo(cc.Files["skills/loop/references/dev-loop.md"]));
            Assert.That(ag.Files["skills/loop/references/dev-loop.md"], Does.Contain("subcore_dev"));

            var agSource = ag.Files["skills/source/SKILL.md"];
            Assert.That(agSource, Does.StartWith("---\nname: source\n"));
            Assert.That(agSource, Does.Contain("how RimWorld decides"));
            Assert.That(agSource, Does.Contain("disable-slash-command: true\n---"));
            Assert.That(agSource, Does.Not.Contain("user-invocable:"));
            Assert.That(agSource, Does.Contain("./references/rimworld-entrypoints.md"));

            var ccSource = cc.Files["skills/source/SKILL.md"];
            Assert.That(ccSource, Does.StartWith("---\nname: source\n"));
            Assert.That(ccSource, Does.Contain("how RimWorld decides"));
            Assert.That(ccSource, Does.Contain("user-invocable: false\n---"));
            Assert.That(ccSource, Does.Not.Contain("disable-slash-command:"));
            Assert.That(ccSource, Does.Contain("./references/rimworld-entrypoints.md"));

            Assert.That(ag.Files["skills/source/references/rimworld-entrypoints.md"], Is.EqualTo(cc.Files["skills/source/references/rimworld-entrypoints.md"]));
            Assert.That(ag.Files["skills/source/references/rimworld-entrypoints.md"], Does.Contain("Verse.ThingComp"));

            var agDefs = ag.Files["skills/defs/SKILL.md"];
            Assert.That(agDefs, Does.StartWith("---\nname: defs\n"));
            Assert.That(agDefs, Does.Contain("XML defs"));
            Assert.That(agDefs, Does.Contain("disable-slash-command: true\n---"));
            Assert.That(agDefs, Does.Not.Contain("user-invocable:"));
            Assert.That(agDefs, Does.Contain("./references/defs-guide.md"));
            Assert.That(agDefs, Does.Contain("subcore_def"));

            var ccDefs = cc.Files["skills/defs/SKILL.md"];
            Assert.That(ccDefs, Does.StartWith("---\nname: defs\n"));
            Assert.That(ccDefs, Does.Contain("XML defs"));
            Assert.That(ccDefs, Does.Contain("user-invocable: false\n---"));
            Assert.That(ccDefs, Does.Not.Contain("disable-slash-command:"));
            Assert.That(ccDefs, Does.Contain("./references/defs-guide.md"));

            Assert.That(ag.Files["skills/defs/references/defs-guide.md"], Is.EqualTo(cc.Files["skills/defs/references/defs-guide.md"]));
            Assert.That(ag.Files["skills/defs/references/defs-guide.md"], Does.Contain("ParentName"));

            var agPatches = ag.Files["skills/patches/SKILL.md"];
            Assert.That(agPatches, Does.StartWith("---\nname: patches\n"));
            Assert.That(agPatches, Does.Contain("XPath PatchOperations"));
            Assert.That(agPatches, Does.Contain("disable-slash-command: true\n---"));
            Assert.That(agPatches, Does.Not.Contain("user-invocable:"));
            Assert.That(agPatches, Does.Contain("./references/xpath-patches.md"));
            Assert.That(agPatches, Does.Contain("subcore_verify"));

            var ccPatches = cc.Files["skills/patches/SKILL.md"];
            Assert.That(ccPatches, Does.StartWith("---\nname: patches\n"));
            Assert.That(ccPatches, Does.Contain("XPath PatchOperations"));
            Assert.That(ccPatches, Does.Contain("user-invocable: false\n---"));
            Assert.That(ccPatches, Does.Not.Contain("disable-slash-command:"));
            Assert.That(ccPatches, Does.Contain("./references/xpath-patches.md"));

            Assert.That(ag.Files["skills/patches/references/xpath-patches.md"], Is.EqualTo(cc.Files["skills/patches/references/xpath-patches.md"]));
            Assert.That(ag.Files["skills/patches/references/xpath-patches.md"], Does.Contain("PatchOperationFindMod"));

            var agHarmony = ag.Files["skills/harmony/SKILL.md"];
            Assert.That(agHarmony, Does.StartWith("---\nname: harmony\n"));
            Assert.That(agHarmony, Does.Contain("Harmony 3.0 C# patches"));
            Assert.That(agHarmony, Does.Contain("disable-slash-command: true\n---"));
            Assert.That(agHarmony, Does.Not.Contain("user-invocable:"));
            Assert.That(agHarmony, Does.Contain("./references/harmony3-patterns.md"));
            Assert.That(agHarmony, Does.Contain("./references/transpilers-and-perf.md"));
            Assert.That(agHarmony, Does.Contain("subcore_harmony"));

            var ccHarmony = cc.Files["skills/harmony/SKILL.md"];
            Assert.That(ccHarmony, Does.StartWith("---\nname: harmony\n"));
            Assert.That(ccHarmony, Does.Contain("Harmony 3.0 C# patches"));
            Assert.That(ccHarmony, Does.Contain("user-invocable: false\n---"));
            Assert.That(ccHarmony, Does.Not.Contain("disable-slash-command:"));
            Assert.That(ccHarmony, Does.Contain("./references/harmony3-patterns.md"));
            Assert.That(ccHarmony, Does.Contain("./references/transpilers-and-perf.md"));

            Assert.That(ag.Files["skills/harmony/references/harmony3-patterns.md"], Is.EqualTo(cc.Files["skills/harmony/references/harmony3-patterns.md"]));
            Assert.That(ag.Files["skills/harmony/references/harmony3-patterns.md"], Does.Contain("Lib.Harmony.Ref"));
            Assert.That(ag.Files["skills/harmony/references/transpilers-and-perf.md"], Is.EqualTo(cc.Files["skills/harmony/references/transpilers-and-perf.md"]));
            Assert.That(ag.Files["skills/harmony/references/transpilers-and-perf.md"], Does.Contain("CodeMatcher"));

            Assert.That(ag.Files["skills/test/SKILL.md"], Is.EqualTo(cc.Files["skills/test/SKILL.md"]));
            Assert.That(ag.Files["rules/AGENTS.md"], Does.Contain("subcore_status(op_id, wait_seconds=15)"));
            Assert.That(ag.Files["rules/AGENTS.md"], Does.Contain("`source` skill (`subcore_src`)"));
            Assert.That(ag.Files["rules/AGENTS.md"], Does.Contain("`defs` skill (`subcore_def`)"));
            Assert.That(ag.Files["rules/AGENTS.md"], Does.Contain("`patches` skill (`subcore_verify`)"));
            Assert.That(ag.Files["rules/AGENTS.md"], Does.Contain("`harmony` skill (`subcore_harmony`)"));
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
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "defs", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "defs", "references", "defs-guide.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "harmony", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "harmony", "references", "harmony3-patterns.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "harmony", "references", "transpilers-and-perf.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "loop", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "loop", "references", "dev-loop.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "patches", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "patches", "references", "xpath-patches.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "source", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "source", "references", "rimworld-entrypoints.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(agDir, "skills", "test", "SKILL.md")), Is.True);

            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "defs", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "defs", "references", "defs-guide.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "harmony", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "harmony", "references", "harmony3-patterns.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "harmony", "references", "transpilers-and-perf.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "loop", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "loop", "references", "dev-loop.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "patches", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "patches", "references", "xpath-patches.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "source", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "source", "references", "rimworld-entrypoints.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "skills", "test", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(ccDir, "CLAUDE.md")), Is.False);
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
}
