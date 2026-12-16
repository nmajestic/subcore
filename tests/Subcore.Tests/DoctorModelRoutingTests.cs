using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Mods;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class DoctorModelRoutingTests
{
    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-doctor-models-").FullName;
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
    public void Disabled_models_routing_produces_empty_model_routing_and_no_extra_cli_lines()
    {
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var nullModelsConfig = new SubcoreConfig { McpCommand = mcpDll, Models = null };
        var disabledModelsConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig { Enabled = false },
        };

        var nullReport = DoctorChecker.Run(
            Host(),
            nullModelsConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());
        var disabledReport = DoctorChecker.Run(
            Host(),
            disabledModelsConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nullReport.ModelRouting, Is.Not.Null.And.Empty);
            Assert.That(disabledReport.ModelRouting, Is.Not.Null.And.Empty);
        }

        var cliHome = Directory.CreateDirectory(Path.Combine(_root, "cli-disabled")).FullName;
        var ccPlugin = Path.Combine(_root, "cli", "cc");
        var cliConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig { Enabled = false },
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride { PluginDir = ccPlugin },
            },
        };
        cliConfig.Save(Path.Combine(cliHome, "subcore", "config.json"));

        var (_, textOut) = Cli.Run(
            cliHome,
            "doctor",
            "--game-dir", game.Folder,
            "--mods-dir", modsDir,
            "--projects-dir", projectsDir);
        var (_, jsonOut) = Cli.Run(
            cliHome,
            "doctor",
            "--json",
            "--game-dir", game.Folder,
            "--mods-dir", modsDir,
            "--projects-dir", projectsDir);

        var json = JsonDocument.Parse(jsonOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(textOut, Does.Not.Contain("models-providers"));
            Assert.That(textOut, Does.Not.Contain("models-sync"));
            Assert.That(textOut, Does.Not.Contain("models-role:"));
            Assert.That(json.GetProperty("model_routing").GetArrayLength(), Is.EqualTo(0));
        }
    }

    [Test]
    public void Enabled_with_all_providers_available_and_synced_reports_ok()
    {
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".t3", "userdata", "settings.json"), """
            {
              "providerInstances": {
                "claude-default": { "driver": "claudeAgent", "enabled": true },
                "codex-default": { "driver": "codex", "enabled": true }
              }
            }
            """);

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                    ["implementer"] = new() { Provider = "codex", Model = "gpt-5.4" },
                },
            },
        };

        var mcp = McpServerLocator.Resolve(Host(), config, system: FakeSystem());
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.ModelRouting, Is.Not.Null);
            var providers = report.ModelRouting!.Single(m => m.Name == "models-providers");
            Assert.That(providers.Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(providers.Detail, Does.Contain("2 roles configured"));
            var sync = report.ModelRouting!.Single(m => m.Name == "models-sync");
            Assert.That(sync.Status, Is.EqualTo(CheckStatus.Ok));
        }
    }

    [Test]
    public void Disabled_provider_in_t3_settings_warns_with_active_fallback_and_fix_guidance()
    {
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        var settingsPath = TouchFile(Path.Combine(_home, ".t3", "userdata", "settings.json"), """
            {
              "providerInstances": {
                "claude-default": { "driver": "claudeAgent", "enabled": true },
                "codex-default": { "driver": "codex", "enabled": false }
              }
            }
            """);

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4",
                        Fallback = new RoleFallbackConfig { Provider = "claude", Tier = "balanced" },
                    },
                },
            },
        };

        var mcp = McpServerLocator.Resolve(Host(), config, system: FakeSystem());
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var roleWarn = report.ModelRouting!.Single(m => m.Name == "models-role:implementer");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(roleWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(roleWarn.Detail, Does.Contain("codex"));
            Assert.That(roleWarn.Detail, Does.Contain("disabled in T3 Code settings.json"));
            Assert.That(roleWarn.Detail, Does.Contain("it will use fallback 'claude/balanced' instead"));
            Assert.That(roleWarn.Fix, Does.Contain(settingsPath));
            Assert.That(roleWarn.Fix, Does.Contain("subcore config roles"));
        }
    }

    [Test]
    public void Uninstalled_provider_with_no_fallback_or_unavailable_fallback_degrades_to_inherit_and_warns_unused_alias()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["unused-cursor"] = new() { Provider = "cursor", Tier = "fast" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "codex", Model = "gpt-5.4" },
                    ["reviewer"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4",
                        Fallback = new RoleFallbackConfig { Provider = "opencode", Model = "openai/gpt-5" },
                    },
                },
            },
        };

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var arch = report.ModelRouting!.Single(m => m.Name == "models-role:architect");
        var rev = report.ModelRouting!.Single(m => m.Name == "models-role:reviewer");
        var alias = report.ModelRouting!.Single(m => m.Name == "models-alias:unused-cursor");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(arch.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(arch.Detail, Does.Contain("not installed"));
            Assert.That(arch.Detail, Does.Contain("so this role will use your session's model"));

            Assert.That(rev.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(rev.Detail, Does.Contain("fallback opencode is also not available"));
            Assert.That(rev.Detail, Does.Contain("so this role will use your session's model"));

            Assert.That(alias.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(alias.Detail, Does.Contain("alias 'unused-cursor'"));
            Assert.That(alias.Detail, Does.Contain("cursor"));
        }
    }

    [Test]
    public void Sync_drift_is_detected_across_hosts_when_models_config_changes_and_cleared_on_reinstall()
    {
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));
        TouchFile(Path.Combine(_home, ".local", "bin", "opencode"));

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var initialConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                    ["navigator"] = new() { Provider = "antigravity", Tier = "fast" },
                },
            },
        };

        var mcp = McpServerLocator.Resolve(Host(), initialConfig, system: FakeSystem());
        HostInstaller.InstallAll(Host(), initialConfig, mcp, FakeSystem());

        var mutatedConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "balanced" },
                    ["navigator"] = new() { Provider = "antigravity", Tier = "deep" },
                    ["implementer"] = new() { Provider = "codex", Model = "gpt-5.4" },
                },
            },
        };

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var driftedReport = DoctorChecker.Run(
            Host(),
            mutatedConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var syncWarn = driftedReport.ModelRouting!.Single(m => m.Name == "models-sync");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(syncWarn.Detail, Does.Contain("these still have old model settings:"));
            Assert.That(syncWarn.Detail, Does.Contain("t3-code"));
            Assert.That(syncWarn.Detail, Does.Contain("claude-code"));
            Assert.That(syncWarn.Detail, Does.Contain("antigravity-cli"));
            Assert.That(syncWarn.Detail, Does.Contain("codex-cli"));
            Assert.That(syncWarn.Detail, Does.Contain("opencode"));
            Assert.That(syncWarn.Fix, Is.EqualTo("Run: subcore install"));

            Assert.That(driftedReport.Hosts.Single(h => h.Id == "t3-code").UpToDate, Is.False);
            Assert.That(driftedReport.Hosts.Single(h => h.Id == "claude-code").UpToDate, Is.False);
            Assert.That(driftedReport.Hosts.Single(h => h.Id == "antigravity-cli").UpToDate, Is.False);
            Assert.That(driftedReport.Hosts.Single(h => h.Id == "codex-cli").UpToDate, Is.False);
            Assert.That(driftedReport.Hosts.Single(h => h.Id == "opencode").UpToDate, Is.False);
        }

        HostInstaller.InstallAll(Host(), mutatedConfig, mcp, FakeSystem());

        var syncedReport = DoctorChecker.Run(
            Host(),
            mutatedConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var syncOk = syncedReport.ModelRouting!.Single(m => m.Name == "models-sync");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncOk.Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(syncedReport.Hosts.Single(h => h.Id == "t3-code").UpToDate, Is.True);
            Assert.That(syncedReport.Hosts.Single(h => h.Id == "claude-code").UpToDate, Is.True);
            Assert.That(syncedReport.Hosts.Single(h => h.Id == "antigravity-cli").UpToDate, Is.True);
            Assert.That(syncedReport.Hosts.Single(h => h.Id == "codex-cli").UpToDate, Is.True);
            Assert.That(syncedReport.Hosts.Single(h => h.Id == "opencode").UpToDate, Is.True);
        }
    }

    [Test]
    public void Repo_agents_md_drift_is_detected_when_mod_subcore_json_models_changes()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;
        var modDir = Directory.CreateDirectory(Path.Combine(projectsDir, "CoolMod")).FullName;
        TouchFile(Path.Combine(modDir, "About", "About.xml"), """
            <ModMetaData>
              <name>Cool Mod</name>
              <author>Tester</author>
              <packageId>tester.coolmod</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);

        var globalConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            ProjectsDir = projectsDir,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        };

        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);
        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "claude", Tier = "balanced" },
                },
            },
        }.Save(modConfigPath);

        var mcp = McpServerLocator.Resolve(Host(), globalConfig, system: FakeSystem());
        HostInstaller.InstallAll(Host(), globalConfig, mcp, FakeSystem());
        AgentsFileGenerator.Sync(new AgentsRequest(modDir, Shims: [], GlobalModels: globalConfig.Models));

        var syncedReport = DoctorChecker.Run(
            Host(),
            globalConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());
        Assert.That(syncedReport.ModelRouting!.Single(m => m.Name == "models-sync").Status, Is.EqualTo(CheckStatus.Ok));

        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        }.Save(modConfigPath);

        var driftedReport = DoctorChecker.Run(
            Host(),
            globalConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());
        var syncWarn = driftedReport.ModelRouting!.Single(m => m.Name == "models-sync");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(syncWarn.Detail, Does.Contain("mod:CoolMod"));
            Assert.That(syncWarn.Fix, Does.Contain("subcore agents sync").And.Not.Contain("subcore install"));
        }
    }

    [Test]
    public void Cli_doctor_json_and_text_render_model_routing_items()
    {
        var cliHome = Directory.CreateDirectory(Path.Combine(_root, "cli-enabled")).FullName;
        var ccPlugin = Path.Combine(_root, "cli", "cc");
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_root, "cli", "projects")).FullName;

        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "codex", Model = "gpt-5.4" },
                },
            },
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride { PluginDir = ccPlugin },
            },
        };
        config.Save(Path.Combine(cliHome, "subcore", "config.json"));

        var (installCode, installOutput) = Cli.Run(cliHome, "install", "--json");
        Assert.That(installCode, Is.EqualTo(0), installOutput);

        var (_, textOutput) = Cli.Run(
            cliHome,
            "doctor",
            "--game-dir", game.Folder,
            "--mods-dir", modsDir,
            "--projects-dir", projectsDir);

        var (_, jsonOutput) = Cli.Run(
            cliHome,
            "doctor",
            "--json",
            "--game-dir", game.Folder,
            "--mods-dir", modsDir,
            "--projects-dir", projectsDir);

        var doctorJson = JsonDocument.Parse(jsonOutput).RootElement;
        var modelRoutingJson = doctorJson.GetProperty("model_routing");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(textOutput, Does.Contain("models-role:architect"));
            Assert.That(textOutput, Does.Contain("models-sync"));
            Assert.That(modelRoutingJson.GetArrayLength(), Is.GreaterThanOrEqualTo(2));

            var items = modelRoutingJson.EnumerateArray().ToList();
            Assert.That(items.Any(e =>
                e.GetProperty("name").GetString() == "models-role:architect" &&
                e.GetProperty("status").GetString() == "warn" &&
                e.GetProperty("detail").GetString()!.Contains("codex") &&
                e.GetProperty("fix").GetString() is not null), Is.True);
            Assert.That(items.Any(e =>
                e.GetProperty("name").GetString() == "models-sync" &&
                e.GetProperty("status").GetString() == "ok"), Is.True);
        }
    }

    [Test]
    public void Windows_host_environment_checks_model_routing_and_codex_sync_without_linux_assumptions()
    {
        var winHome = Path.Combine(_root, "win-home");
        var appData = Path.Combine(winHome, "AppData", "Roaming");
        var localAppData = Path.Combine(winHome, "AppData", "Local");
        var codexConfig = Path.Combine(winHome, ".codex", "config.toml");
        var t3Settings = Path.Combine(winHome, ".t3", "userdata", "settings.json");
        var t3Bundle = Path.Combine(winHome, ".t3", "userdata", "subcore");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);
        TouchFile(Path.Combine(winHome, ".t3", "bin", "t3.exe"));
        TouchFile(t3Settings, """
            {
              "providerInstances": {
                "codex-default": { "driver": "codex", "enabled": true }
              }
            }
            """);

        var winVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["APPDATA"] = appData,
            ["LOCALAPPDATA"] = localAppData,
        };
        var winHost = new HostEnvironment(winHome, k => winVars.GetValueOrDefault(k)) { IsWindows = true };
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "codex", Model = "gpt-5.4" },
                },
            },
            Hosts = new HostOverridesConfig
            {
                CodexCli = new HostOverride { ConfigFile = codexConfig },
                T3Code = new HostOverride { ConfigFile = t3Settings, PluginDir = t3Bundle },
            },
        };

        var sys = SystemPaths.For(winHost);
        var mcp = McpServerLocator.Resolve(winHost, config, system: sys);
        HostInstaller.InstallAll(winHost, config, mcp, sys);

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(winHome, "Projects")).FullName;

        var report = DoctorChecker.Run(
            winHost,
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            sys,
            OkProbes());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.ModelRouting!.Single(m => m.Name == "models-providers").Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(report.ModelRouting!.Single(m => m.Name == "models-sync").Status, Is.EqualTo(CheckStatus.Ok));
        }
    }

    [Test]
    public void Standalone_codex_with_stale_agents_md_after_disabling_models_warns_not_up_to_date()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        var enabledConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "codex", Model = "gpt-5.4" },
                },
            },
        };

        var mcp = McpServerLocator.Resolve(Host(), enabledConfig, system: FakeSystem());
        HostInstaller.InstallAll(Host(), enabledConfig, mcp, FakeSystem());

        var disabledConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig { Enabled = false },
        };

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            disabledConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var codexHost = report.Hosts.Single(h => h.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codexHost.UpToDate, Is.False);
            Assert.That(codexHost.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(codexHost.Fix, Does.Contain("subcore install"));
        }
    }

    [Test]
    public void Invalid_mod_subcore_json_emits_explicit_models_mod_warning_instead_of_silently_ignoring()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;
        var modDir = Directory.CreateDirectory(Path.Combine(projectsDir, "CoolMod")).FullName;
        TouchFile(Path.Combine(modDir, "About", "About.xml"), """
            <ModMetaData>
              <name>Cool Mod</name>
              <author>Tester</author>
              <packageId>tester.coolmod</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);
        TouchFile(Path.Combine(modDir, "AGENTS.md"), "# Cool Mod\n<!-- subcore:begin -->\nstale\n<!-- subcore:end -->\n");

        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);
        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Use = "deleted-alias" },
                },
            },
        }.Save(modConfigPath);

        var globalConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            ProjectsDir = projectsDir,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        };

        var report = DoctorChecker.Run(
            Host(),
            globalConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var modWarn = report.ModelRouting!.Single(m => m.Name == "models-mod:CoolMod");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(modWarn.Detail, Does.Contain("invalid model settings in CoolMod/subcore.json"));
            Assert.That(modWarn.Fix, Does.Contain(modConfigPath));
            Assert.That(report.ModelRouting!.Any(m => m.Name == "models-sync" && m.Status == CheckStatus.Ok), Is.False);
        }
    }

    [Test]
    public void Disabled_antigravity_in_gemini_config_warns_role_targeting_antigravity()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        TouchFile(Path.Combine(_home, ".gemini", "config", "config.json"), """
            {
              "plugins": {
                "subcore": {
                  "enabled": false
                }
              }
            }
            """);

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["navigator"] = new() { Provider = "antigravity", Tier = "fast" },
                },
            },
        };

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var roleWarn = report.ModelRouting!.Single(m => m.Name == "models-role:navigator");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(roleWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(roleWarn.Detail, Does.Contain("disabled in Antigravity config"));
            Assert.That(roleWarn.Fix, Does.Contain("plugins.subcore.enabled"));
        }
    }

    [Test]
    public void Role_with_available_primary_and_unavailable_fallback_emits_models_fallback_warning()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        var config = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new()
                    {
                        Provider = "claude",
                        Tier = "deep",
                        Fallback = new RoleFallbackConfig { Provider = "codex", Model = "gpt-5.4" },
                    },
                },
            },
        };

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var fbWarn = report.ModelRouting!.Single(m => m.Name == "models-fallback:architect");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(fbWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(fbWarn.Detail, Does.Contain("role 'architect' works with 'claude/deep'"));
            Assert.That(fbWarn.Detail, Does.Contain("but its fallback uses codex, which is not available here (not installed)"));
            Assert.That(fbWarn.Detail, Does.Contain("so without the primary this role will use your session's model"));
            Assert.That(report.ModelRouting!.Any(m => m.Name == "models-providers"), Is.False);
        }
    }

    [Test]
    public void Mod_initialized_with_cli_mode_and_no_shims_reports_models_sync_ok()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;
        var modDir = Directory.CreateDirectory(Path.Combine(projectsDir, "CliMod")).FullName;
        TouchFile(Path.Combine(modDir, "About", "About.xml"), """
            <ModMetaData>
              <name>CLI Mod</name>
              <author>Tester</author>
              <packageId>tester.climod</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);

        var globalConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            ProjectsDir = projectsDir,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        };

        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "claude", Tier = "balanced" },
                },
            },
        }.Save(Path.Combine(modDir, ModConfig.FileName));

        var initResult = AgentsFileGenerator.Init(new AgentsRequest(
            modDir,
            Mode: AgentsToolMode.Cli,
            Shims: [],
            GlobalModels: globalConfig.Models));
        Assert.That(initResult.Ok, Is.True, initResult.Error);

        var report = DoctorChecker.Run(
            Host(),
            globalConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        Assert.That(report.ModelRouting!.Single(m => m.Name == "models-sync").Status, Is.EqualTo(CheckStatus.Ok));
    }

    [Test]
    public void Invalid_mod_subcore_json_without_agents_md_still_emits_models_mod_warning()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;
        var modDir = Directory.CreateDirectory(Path.Combine(projectsDir, "CoolMod")).FullName;
        TouchFile(Path.Combine(modDir, "About", "About.xml"), """
            <ModMetaData>
              <name>Cool Mod</name>
              <author>Tester</author>
              <packageId>tester.coolmod</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);

        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Use = "deleted-alias" },
                },
            },
        }.Save(Path.Combine(modDir, ModConfig.FileName));

        var globalConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            ProjectsDir = projectsDir,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        };

        var report = DoctorChecker.Run(
            Host(),
            globalConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var modWarn = report.ModelRouting!.Single(m => m.Name == "models-mod:CoolMod");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(modWarn.Detail, Does.Contain("deleted-alias"));
        }
    }

    [Test]
    public void Standalone_codex_with_orphaned_begin_marker_and_disabled_models_stays_up_to_date()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        var disabledConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig { Enabled = false },
        };

        var mcp = McpServerLocator.Resolve(Host(), disabledConfig, system: FakeSystem());
        HostInstaller.InstallAll(Host(), disabledConfig, mcp, FakeSystem());

        TouchFile(
            Path.Combine(_home, ".codex", "AGENTS.md"),
            "# Custom Notes\n<!-- subcore:begin -->\norphaned without end marker\n");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            disabledConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var codexHost = report.Hosts.Single(h => h.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codexHost.UpToDate, Is.True);
            Assert.That(codexHost.Status, Is.EqualTo(CheckStatus.Ok));
        }
    }

    [Test]
    public void Invalid_in_memory_models_config_reports_models_config_fail_without_crashing_check_hosts()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        var invalidConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "missing_alias" },
                },
            },
        };

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var report = DoctorChecker.Run(
            Host(),
            invalidConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.ModelRouting, Is.Not.Null);
            Assert.That(report.ModelRouting!.Any(i => i.Name == "models-config" && i.Status == CheckStatus.Fail), Is.True);
        }
    }

    [Test]
    public void Sync_drift_with_both_host_and_mod_names_both_fix_commands()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;
        var modDir = Directory.CreateDirectory(Path.Combine(projectsDir, "BothDriftMod")).FullName;
        TouchFile(Path.Combine(modDir, "About", "About.xml"), """
            <ModMetaData>
              <name>Both Drift Mod</name>
              <author>Tester</author>
              <packageId>tester.bothdriftmod</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);

        var initialConfig = new SubcoreConfig
        {
            McpCommand = mcpDll,
            ProjectsDir = projectsDir,
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        };

        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);
        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "claude", Tier = "balanced" },
                },
            },
        }.Save(modConfigPath);

        var mcp = McpServerLocator.Resolve(Host(), initialConfig, system: FakeSystem());
        HostInstaller.InstallAll(Host(), initialConfig, mcp, FakeSystem());
        AgentsFileGenerator.Sync(new AgentsRequest(modDir, Shims: [], GlobalModels: initialConfig.Models));

        // Drift both the host config and the mod config.
        var mutatedConfig = initialConfig with
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Provider = "claude", Tier = "balanced" },
                },
            },
        };
        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        }.Save(modConfigPath);

        var report = DoctorChecker.Run(
            Host(),
            mutatedConfig,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            OkProbes());

        var syncWarn = report.ModelRouting!.Single(m => m.Name == "models-sync");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncWarn.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(syncWarn.Detail, Does.Contain("claude-code").And.Contain("mod:BothDriftMod"));
            Assert.That(syncWarn.Fix, Does.Contain("subcore install").And.Contain("subcore agents sync"));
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

    private static DoctorProbes OkProbes() => new(
        ProbeMcp: _ => new McpProbeResult(true, 10, "MCP server started (10 tools)"),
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

    private static string TouchFile(string path, string content = "")
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
        return path;
    }
}
