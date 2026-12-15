using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class UninstallAndDoctorTests
{
    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-uninstall-doctor-").FullName;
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
    public void Uninstall_removes_plugins_and_subcore_desktop_entry_without_touching_other_configs()
    {
        SetupAllFourHosts();

        var geminiConfig = TouchFile(Path.Combine(_home, ".gemini", "config", "config.json"), "{\"sentinel\":\"gemini\"}\n");
        var geminiMcp = TouchFile(Path.Combine(_home, ".gemini", "config", "mcp_config.json"), "{\"sentinel\":\"mcp\"}\n");
        var claudeSettings = TouchFile(Path.Combine(_home, ".claude", "settings.json"), "{\"sentinel\":\"claude\"}\n");

        var desktopConfig = Path.Combine(_configHome, "Claude", "claude_desktop_config.json");
        TouchFile(desktopConfig, """
            {
              "theme": "dark",
              "mcpServers": {
                "other": {
                  "command": "/usr/bin/other",
                  "args": ["--flag"]
                }
              }
            }
            """);

        var subcoreConfigPath = SubcoreConfig.FilePath(Host());
        var config = new SubcoreConfig { ProjectsDir = "/tmp/projects" };
        config.Save(subcoreConfigPath);
        var originalSubcoreConfig = File.ReadAllText(subcoreConfigPath);

        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        var first = HostUninstaller.UninstallAll(Host(), config, purge: false, FakeSystem());
        var second = HostUninstaller.UninstallAll(Host(), config, purge: false, FakeSystem());

        var desktopBackups = Directory.GetFiles(Path.GetDirectoryName(desktopConfig)!, "claude_desktop_config.json.bak.*");

        using (Assert.EnterMultipleScope())
        {
            var removedTargets = new HashSet<string>(["antigravity-plugin", "claude-code-plugin", "claude-desktop-mcp"]);
            Assert.That(first.Where(e => removedTargets.Contains(e.Target)).All(e => e.Status == UninstallStatus.Removed), Is.True);
            Assert.That(first.Where(e => !removedTargets.Contains(e.Target)).All(e => e.Status == UninstallStatus.NotInstalled), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_home, ".gemini", "config", "plugins", "subcore")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_home, ".claude", "skills", "subcore")), Is.False);

            // Only 2 backups total: 1 from InstallAll, 1 from first UninstallAll (second UninstallAll created none).
            Assert.That(desktopBackups, Has.Length.EqualTo(2));
            Assert.That(File.Exists(desktopConfig), Is.True);

            var parsedDesktop = JsonDocument.Parse(File.ReadAllText(desktopConfig)).RootElement;
            Assert.That(parsedDesktop.GetProperty("theme").GetString(), Is.EqualTo("dark"));
            Assert.That(parsedDesktop.GetProperty("mcpServers").TryGetProperty("other", out _), Is.True);
            Assert.That(parsedDesktop.GetProperty("mcpServers").TryGetProperty("subcore", out _), Is.False);

            Assert.That(File.ReadAllText(geminiConfig), Is.EqualTo("{\"sentinel\":\"gemini\"}\n"));
            Assert.That(File.ReadAllText(geminiMcp), Is.EqualTo("{\"sentinel\":\"mcp\"}\n"));
            Assert.That(File.ReadAllText(claudeSettings), Is.EqualTo("{\"sentinel\":\"claude\"}\n"));
            Assert.That(File.ReadAllText(subcoreConfigPath), Is.EqualTo(originalSubcoreConfig));

            Assert.That(second.All(e => e.Status == UninstallStatus.NotInstalled), Is.True);
        }
    }

    [Test]
    public void Uninstall_purge_deletes_subcore_config_and_reinstall_restores_setup()
    {
        SetupAllFourHosts();

        var subcoreConfigPath = SubcoreConfig.FilePath(Host());
        var config = new SubcoreConfig { ProjectsDir = "/tmp/projects" };
        config.Save(subcoreConfigPath);

        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        var purged = HostUninstaller.UninstallAll(Host(), config, purge: true, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(purged.Any(e => e.Target == "subcore-config" && e.Status == UninstallStatus.Removed), Is.True);
            Assert.That(File.Exists(subcoreConfigPath), Is.False);
            Assert.That(Directory.Exists(Path.GetDirectoryName(subcoreConfigPath)!), Is.False);
        }

        var reinstalled = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(reinstalled.Count(r => r.Found), Is.EqualTo(4));
            Assert.That(reinstalled.Where(r => r.Found).All(r => r.Status == InstallStatus.Installed), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_home, ".gemini", "config", "plugins", "subcore")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_home, ".claude", "skills", "subcore")), Is.True);
            Assert.That(PluginBundle.ClaudeDesktopHasServer(
                Path.Combine(_configHome, "Claude", "claude_desktop_config.json"),
                mcp), Is.True);
        }
    }

    [Test]
    public void Doctor_probes_real_mcp_server_and_reports_up_to_date_hosts()
    {
        SetupAllFourHosts();

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        Assert.That(File.Exists(mcpDll), Is.True, $"Expected {mcpDll} to exist");

        var config = new SubcoreConfig { McpCommand = mcpDll };
        var mcp = McpServerLocator.Resolve(Host(), config, system: FakeSystem());
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;
        var icdDir = Directory.CreateDirectory(Path.Combine(_root, "icd.d")).FullName;
        TouchFile(Path.Combine(icdDir, "radeon_icd.x86_64.json"), "{}");

        var probes = new DoctorProbes(
            ProbeMcp: cmd => McpStartupProbe.Probe(cmd),
            RunCommand: (cmd, _) => cmd switch
            {
                "dotnet" => (true, 0, "10.0.100 [/usr/share/dotnet/sdk]\n"),
                "git" => (true, 0, "git version 2.47.0\n"),
                "glslangValidator" => (true, 0, "Glslang Version: 15.0.0\n"),
                "vulkaninfo" => (false, -1, string.Empty),
                _ => (false, -1, string.Empty),
            },
            HasVulkanLoader: () => true,
            VulkanIcdDirs: [icdDir]);

        var report = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            probes);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.Hosts, Has.Count.EqualTo(9));
            var foundHosts = report.Hosts.Where(h => h.Found).ToList();
            Assert.That(foundHosts, Has.Count.EqualTo(4));
            foreach (var h in foundHosts)
            {
                Assert.That(h.Status, Is.EqualTo(CheckStatus.Ok), $"{h.Id}: {h.Detail}");
                Assert.That(h.Registered, Is.True, h.Id);
                Assert.That(h.UpToDate, Is.True, h.Id);
                Assert.That(h.McpOk, Is.True, h.Id);
            }

            foreach (var h in report.Hosts.Where(h => !h.Found))
                Assert.That(h.Status, Is.EqualTo(CheckStatus.NotFound), h.Id);

            Assert.That(report.Hosts.Single(h => h.Id == "claude-desktop").InstallMethod, Is.EqualTo(InstallMethod.Aur));
            Assert.That(report.Hosts.Single(h => h.Id == "antigravity-app").InstallMethod, Is.EqualTo(InstallMethod.Tarball));
        }
    }

    [Test]
    public void Doctor_reports_outdated_plugin_disabled_plugin_and_failing_mcp_probe()
    {
        SetupAllFourHosts();

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var config = new SubcoreConfig { McpCommand = mcpDll };
        var mcp = McpServerLocator.Resolve(Host(), config, system: FakeSystem());
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        // 1. Outdated plugin: modify Claude Code plugin manifest.
        var ccManifest = Path.Combine(_home, ".claude", "skills", "subcore", ".claude-plugin", "plugin.json");
        File.WriteAllText(ccManifest, "{\"name\":\"subcore\",\"version\":\"0.0.1\"}\n");

        // 2. Disabled plugin: disable subcore in Antigravity config.json.
        TouchFile(Path.Combine(_home, ".gemini", "config", "config.json"), """
            {
              "plugins": {
                "subcore": {
                  "enabled": false
                }
              }
            }
            """);

        // 3. Failing MCP probe: point Claude Desktop at a nonexistent binary.
        var desktopConfig = Path.Combine(_configHome, "Claude", "claude_desktop_config.json");
        TouchFile(desktopConfig, """
            {
              "mcpServers": {
                "subcore": {
                  "command": "/nonexistent/subcore-mcp-missing",
                  "args": []
                }
              }
            }
            """);

        var probes = OkPrerequisitesProbes(useRealMcpProbe: true);
        var report = DoctorChecker.Run(Host(), config, new PathOverrides(), FakeSystem(), probes);

        var cc = report.Hosts.Single(h => h.Id == "claude-code");
        var agApp = report.Hosts.Single(h => h.Id == "antigravity-app");
        var cd = report.Hosts.Single(h => h.Id == "claude-desktop");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cc.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(cc.UpToDate, Is.False);
            Assert.That(cc.McpOk, Is.True);
            Assert.That(cc.Fix, Does.Contain("subcore install"));

            Assert.That(agApp.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(agApp.Detail, Does.Contain("disabled"));
            Assert.That(agApp.Fix, Is.Not.Null);

            Assert.That(cd.Status, Is.EqualTo(CheckStatus.Fail));
            Assert.That(cd.McpOk, Is.False);
            Assert.That(cd.Fix, Does.Contain("subcore install"));
            Assert.That(report.Ok, Is.False);
        }
    }

    [Test]
    public void Doctor_checks_prerequisites_including_optional_glslang_and_vulkan_icds()
    {
        var emptyIcdDir = Directory.CreateDirectory(Path.Combine(_root, "empty-icd")).FullName;
        var validIcdDir = Directory.CreateDirectory(Path.Combine(_root, "valid-icd")).FullName;
        TouchFile(Path.Combine(validIcdDir, "radeon_icd.json"), "{}");

        // Case 1: missing glslangValidator -> Warn (report.Ok stays true when everything else is Ok); valid Vulkan loader + ICD -> Ok.
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var reportMissingGlslang = DoctorChecker.Run(
            Host(),
            new SubcoreConfig(),
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            new DoctorProbes(
                ProbeMcp: _ => new McpProbeResult(true, 10, "MCP server started (10 tools)"),
                RunCommand: (cmd, _) => cmd switch
                {
                    "dotnet" => (true, 0, "10.0.100 [/usr/share/dotnet/sdk]\n"),
                    "git" => (true, 0, "git version 2.47.0\n"),
                    "glslangValidator" => (false, -1, string.Empty),
                    "vulkaninfo" => (false, -1, string.Empty),
                    _ => (false, -1, string.Empty),
                },
                HasVulkanLoader: () => true,
                VulkanIcdDirs: [validIcdDir]));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reportMissingGlslang.Ok, Is.True);
            var glslang = reportMissingGlslang.Prerequisites.Single(p => p.Name == "glslangValidator");
            Assert.That(glslang.Status, Is.EqualTo(CheckStatus.Warn));

            var vulkan = reportMissingGlslang.Prerequisites.Single(p => p.Name == "vulkan");
            Assert.That(vulkan.Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(vulkan.Detail, Does.Contain("radeon_icd.json"));
        }

        // Case 2: missing .NET 10 SDK and missing Vulkan ICD -> Fail with fixes.
        var reportMissingNetAndIcd = DoctorChecker.Run(
            Host(),
            new SubcoreConfig(),
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            new DoctorProbes(
                ProbeMcp: _ => new McpProbeResult(true, 10, "MCP server started (10 tools)"),
                RunCommand: (cmd, _) => cmd switch
                {
                    "dotnet" => (true, 0, "8.0.400 [/usr/share/dotnet/sdk]\n"),
                    "git" => (true, 0, "git version 2.47.0\n"),
                    "glslangValidator" => (false, -1, string.Empty),
                    "vulkaninfo" => (false, -1, string.Empty),
                    _ => (false, -1, string.Empty),
                },
                HasVulkanLoader: () => true,
                VulkanIcdDirs: [emptyIcdDir]));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reportMissingNetAndIcd.Ok, Is.False);
            var dotnet = reportMissingNetAndIcd.Prerequisites.Single(p => p.Name == "dotnet-sdk");
            Assert.That(dotnet.Status, Is.EqualTo(CheckStatus.Fail));
            Assert.That(dotnet.Fix, Is.Not.Null);

            var vulkan = reportMissingNetAndIcd.Prerequisites.Single(p => p.Name == "vulkan");
            Assert.That(vulkan.Status, Is.EqualTo(CheckStatus.Fail));
            Assert.That(vulkan.Fix, Is.Not.Null);
        }
    }

    [Test]
    public void Cli_uninstall_and_doctor_json_work_end_to_end()
    {
        var cliHome = Directory.CreateDirectory(Path.Combine(_root, "cli-home")).FullName;
        var ccPlugin = Path.Combine(_root, "cli", "cc");
        var cdConfig = Path.Combine(_root, "cli", "cd.json");
        var agPlugin = Path.Combine(_root, "cli", "ag");
        var codexConfig = Path.Combine(_root, "cli", "codex.toml");
        var cursorConfig = Path.Combine(_root, "cli", "cursor.json");
        var opencodeConfig = Path.Combine(_root, "cli", "opencode.json");
        var vscodeConfig = Path.Combine(_root, "cli", "vscode.json");
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_root, "cli", "projects")).FullName;

        var configPath = Path.Combine(cliHome, "subcore", "config.json");
        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride { PluginDir = ccPlugin },
                ClaudeDesktop = new HostOverride { ConfigFile = cdConfig, PluginDir = ccPlugin },
                AntigravityApp = new HostOverride { PluginDir = agPlugin },
                AntigravityCli = new HostOverride { PluginDir = agPlugin },
                CodexCli = new HostOverride { ConfigFile = codexConfig },
                Cursor = new HostOverride { ConfigFile = cursorConfig },
                OpenCode = new HostOverride { ConfigFile = opencodeConfig },
                VsCode = new HostOverride { ConfigFile = vscodeConfig },
            },
        };
        config.Save(configPath);

        var (installCode, installOutput) = Cli.Run(cliHome, "install", "--json");
        Assert.That(installCode, Is.EqualTo(0), installOutput);

        var (doctorCode, doctorOutput) = Cli.Run(
            cliHome,
            "doctor",
            "--json",
            "--game-dir", game.Folder,
            "--mods-dir", modsDir,
            "--projects-dir", projectsDir);
        var doctorJson = JsonDocument.Parse(doctorOutput).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(doctorCode, Is.EqualTo(0).Or.EqualTo(1), doctorOutput);
            Assert.That(doctorJson.GetProperty("command").GetString(), Is.EqualTo("doctor"));
            Assert.That(doctorJson.GetProperty("hosts").GetArrayLength(), Is.EqualTo(9));
            Assert.That(doctorJson.GetProperty("paths").GetArrayLength(), Is.EqualTo(4));
            Assert.That(doctorJson.GetProperty("prerequisites").GetArrayLength(), Is.EqualTo(4));
        }

        var (uninstallCode, uninstallOutput) = Cli.Run(cliHome, "uninstall", "--json");
        var uninstallJson = JsonDocument.Parse(uninstallOutput).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(uninstallCode, Is.EqualTo(0), uninstallOutput);
            Assert.That(uninstallJson.GetProperty("command").GetString(), Is.EqualTo("uninstall"));
            Assert.That(uninstallJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(uninstallJson.GetProperty("purge").GetBoolean(), Is.False);
            Assert.That(uninstallJson.GetProperty("entries").GetArrayLength(), Is.GreaterThanOrEqualTo(3));
            Assert.That(File.Exists(configPath), Is.True);
        }
    }

    private void SetupAllFourHosts()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        TouchFile(Path.Combine(_sysRoot, "opt", "Antigravity", "antigravity"));
        Directory.CreateDirectory(Path.Combine(_sysRoot, "opt", "claude-desktop"));
        TouchFile(Path.Combine(_sysRoot, "etc", "arch-release"));
    }

    private DoctorProbes OkPrerequisitesProbes(bool useRealMcpProbe) => new(
        ProbeMcp: useRealMcpProbe
            ? cmd => McpStartupProbe.Probe(cmd)
            : _ => new McpProbeResult(true, 10, "MCP server started (10 tools)"),
        RunCommand: (cmd, _) => cmd switch
        {
            "dotnet" => (true, 0, "10.0.100 [/usr/share/dotnet/sdk]\n"),
            "git" => (true, 0, "git version 2.47.0\n"),
            "glslangValidator" => (true, 0, "Glslang Version: 15.0.0\n"),
            "vulkaninfo" => (true, 0, "vulkaninfo ok\n"),
            _ => (false, -1, string.Empty),
        },
        HasVulkanLoader: () => true,
        VulkanIcdDirs: []);

    [Test]
    public void Doctor_t3_code_checks_registered_not_registered_disabled_agent_list_probe_failure_and_duplicates()
    {
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        var settingsPath = Path.Combine(_home, ".t3", "userdata", "settings.json");
        var mcpBin = TouchFile(Path.Combine(_sysRoot, "usr", "local", "bin", "subcore-mcp"));
        var mcpBinJson = JsonSerializer.Serialize(mcpBin);
        var projectsDir = Path.Combine(_root, "projects");
        var modsDir = Path.Combine(_root, "mods");
        var gameDir = Path.Combine(_root, "RimWorld");
        Directory.CreateDirectory(projectsDir);
        Directory.CreateDirectory(modsDir);
        Directory.CreateDirectory(gameDir);
        TouchFile(Path.Combine(gameDir, "RimWorld"));

        var config = new SubcoreConfig { McpCommand = mcpBin };
        var overrides = new PathOverrides(projectsDir, gameDir, modsDir);

        // 1. Not registered -> Warn
        var notReg = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), OkPrerequisitesProbes(useRealMcpProbe: false))
            .Hosts.Single(h => h.Id == "t3-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(notReg.Found, Is.True);
            Assert.That(notReg.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(notReg.Registered, Is.False);
        }

        // 2. Installed cleanly -> Ok
        HostInstaller.InstallAll(Host(), config, new McpServerCommand(mcpBin, []), FakeSystem());
        var okReport = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), OkPrerequisitesProbes(useRealMcpProbe: false))
            .Hosts.Single(h => h.Id == "t3-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(okReport.Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(okReport.Registered, Is.True);
            Assert.That(okReport.UpToDate, Is.True);
            Assert.That(okReport.McpOk, Is.True);
        }

        // 3. enabled: false -> Warn
        TouchFile(settingsPath, $$"""
            {
              "mcpServers": {
                "subcore": {
                  "enabled": false,
                  "transport": { "type": "stdio", "command": {{mcpBinJson}}, "args": [], "env": [] }
                }
              }
            }
            """);
        var disabledReport = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), OkPrerequisitesProbes(useRealMcpProbe: false))
            .Hosts.Single(h => h.Id == "t3-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(disabledReport.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(disabledReport.Fix, Does.Contain("mcpServers.subcore"));
        }

        // 4. disabledAgentMcpServers contains "subcore" -> Warn explaining claudeAgent / deniedMcpServers
        TouchFile(settingsPath, $$"""
            {
              "disabledAgentMcpServers": ["subcore"],
              "mcpServers": {
                "subcore": {
                  "enabled": true,
                  "transport": { "type": "stdio", "command": {{mcpBinJson}}, "args": [], "env": [] }
                }
              }
            }
            """);
        var agentDisabledReport = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), OkPrerequisitesProbes(useRealMcpProbe: false))
            .Hosts.Single(h => h.Id == "t3-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(agentDisabledReport.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(agentDisabledReport.Detail, Does.Contain("deniedMcpServers"));
            Assert.That(agentDisabledReport.Fix, Does.Contain("disabledAgentMcpServers"));
        }

        // 5. Startup probe failure -> Fail
        TouchFile(settingsPath, "{}");
        HostInstaller.InstallAll(Host(), config, new McpServerCommand(mcpBin, []), FakeSystem());
        var failingProbes = OkPrerequisitesProbes(useRealMcpProbe: false) with
        {
            ProbeMcp = _ => new McpProbeResult(false, 0, "process exited with code 1"),
        };
        var failedReport = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), failingProbes)
            .Hosts.Single(h => h.Id == "t3-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(failedReport.Status, Is.EqualTo(CheckStatus.Fail));
            Assert.That(failedReport.McpOk, Is.False);
        }

        // 6. Duplicate subcore MCP in ~/.claude.json -> Warn
        TouchFile(Path.Combine(_home, ".claude.json"), """
            {
              "mcpServers": {
                "subcore": { "command": "/usr/local/bin/subcore-mcp", "args": [] }
              }
            }
            """);
        var duplicateReport = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), OkPrerequisitesProbes(useRealMcpProbe: false))
            .Hosts.Single(h => h.Id == "t3-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(duplicateReport.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(duplicateReport.Detail, Does.Contain(".claude.json"));
        }

        // 7. FindDuplicateSources detects ~/.claude/skills/subcore/.mcp.json even without ClaudeCode detected,
        // and Doctor reports claude-code as Warn (blocked by disabledAgentMcpServers) rather than "not registered".
        File.Delete(Path.Combine(_home, ".claude.json"));
        var claudeMcpJson = TouchFile(Path.Combine(_home, ".claude", "skills", "subcore", ".mcp.json"), """
            {
              "mcpServers": {
                "subcore": { "command": "/usr/local/bin/subcore-mcp", "args": [] }
              }
            }
            """);
        var conflictsWithoutClaudeDetected = T3CodeSettings.FindDuplicateSources(Host(), [], t3SettingsPath: null);
        Assert.That(conflictsWithoutClaudeDetected, Has.Some.Contains(claudeMcpJson));
        File.Delete(claudeMcpJson);

        TouchFile(Path.Combine(_home, ".claude", "skills", "subcore", ".claude-plugin", "plugin.json"), "{\"name\":\"subcore\"}");
        TouchFile(settingsPath, $$"""
            {
              "disabledAgentMcpServers": ["subcore"],
              "mcpServers": {
                "subcore": {
                  "enabled": true,
                  "transport": { "type": "stdio", "command": {{mcpBinJson}}, "args": [], "env": [] }
                }
              }
            }
            """);
        var blockedReport = DoctorChecker.Run(Host(), config, overrides, FakeSystem(), OkPrerequisitesProbes(useRealMcpProbe: false));
        var ccBlocked = blockedReport.Hosts.Single(h => h.Id == "claude-code");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ccBlocked.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(ccBlocked.Detail, Does.Contain("delegated to T3 Code, but blocked by disabledAgentMcpServers"));
            Assert.That(ccBlocked.Fix, Does.Contain("disabledAgentMcpServers"));
            Assert.That(ccBlocked.Fix, Does.Not.Contain("subcore install"));
        }
    }

    [Test]
    public void Uninstall_t3_code_removes_subcore_with_backup_and_preserves_settings_and_secrets()
    {
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        var settingsPath = Path.Combine(_home, ".t3", "userdata", "settings.json");
        TouchFile(settingsPath, """
            {
              "mcpGatewayEnabled": true,
              "providerInstances": { "claude-default": { "driver": "claudeAgent" } },
              "mcpServers": {
                "other": {
                  "enabled": true,
                  "transport": {
                    "type": "http",
                    "url": "https://example.com/mcp",
                    "headers": [
                      {
                        "name": "Token",
                        "value": "",
                        "sensitive": true,
                        "valueRedacted": true,
                        "storedAs": { "server": "other", "variable": "Token" }
                      }
                    ]
                  }
                }
              }
            }
            """);

        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());

        var first = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem())
            .Single(e => e.Target == "t3-code-mcp");
        var second = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem())
            .Single(e => e.Target == "t3-code-mcp");

        var parsed = JsonDocument.Parse(File.ReadAllText(settingsPath)).RootElement;
        var otherHeader = parsed.GetProperty("mcpServers").GetProperty("other")
            .GetProperty("transport").GetProperty("headers")[0];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(first.BackupPath, Is.Not.Null);
            Assert.That(second.Status, Is.EqualTo(UninstallStatus.NotInstalled));

            Assert.That(parsed.GetProperty("mcpServers").TryGetProperty("subcore", out _), Is.False);
            Assert.That(parsed.GetProperty("mcpServers").TryGetProperty("other", out _), Is.True);
            Assert.That(parsed.GetProperty("mcpGatewayEnabled").GetBoolean(), Is.True);
            Assert.That(parsed.GetProperty("providerInstances").GetProperty("claude-default").GetProperty("driver").GetString(), Is.EqualTo("claudeAgent"));
            Assert.That(otherHeader.GetProperty("sensitive").GetBoolean(), Is.True);
            Assert.That(otherHeader.GetProperty("valueRedacted").GetBoolean(), Is.True);
            Assert.That(otherHeader.GetProperty("storedAs").GetProperty("variable").GetString(), Is.EqualTo("Token"));
        }
    }

    private HostEnvironment Host(Dictionary<string, string>? vars = null)
    {
        vars ??= [];
        vars.TryAdd("XDG_CONFIG_HOME", _configHome);
        return new HostEnvironment(_home, name => vars.GetValueOrDefault(name)) { IsWindows = false };
    }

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
}
