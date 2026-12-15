using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

public class InstallTests
{
    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-install-test-").FullName;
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
    public void Detects_hosts_across_official_aur_appimage_tarball_and_fresh_installs()
    {
        // Case 1: Claude Code official (~/.local/bin/claude), Claude Desktop AUR (/opt/claude-desktop + /etc/arch-release),
        // Antigravity App tarball (/opt/Antigravity/antigravity), Antigravity CLI official (~/.local/bin/agy)
        var localBin = TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        Directory.CreateDirectory(Path.Combine(_sysRoot, "opt", "claude-desktop"));
        TouchFile(Path.Combine(_sysRoot, "etc", "arch-release"));
        TouchFile(Path.Combine(_sysRoot, "opt", "Antigravity", "antigravity"));

        var detected = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            var cc = detected.Single(h => h.Kind == HostKind.ClaudeCode);
            Assert.That(cc.Found, Is.True);
            Assert.That(cc.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(cc.BinaryPath, Is.EqualTo(localBin));

            var cd = detected.Single(h => h.Kind == HostKind.ClaudeDesktop);
            Assert.That(cd.Found, Is.True);
            Assert.That(cd.InstallMethod, Is.EqualTo(InstallMethod.Aur));

            var agApp = detected.Single(h => h.Kind == HostKind.AntigravityApp);
            Assert.That(agApp.Found, Is.True);
            Assert.That(agApp.InstallMethod, Is.EqualTo(InstallMethod.Tarball));

            var agCli = detected.Single(h => h.Kind == HostKind.AntigravityCli);
            Assert.That(agCli.Found, Is.True);
            Assert.That(agCli.InstallMethod, Is.EqualTo(InstallMethod.Official));
        }

        // Case 2: Claude Desktop .deb Official (/usr/lib/claude-desktop + /usr/share/doc/claude-desktop) and Antigravity App AUR (license file)
        ResetSysRoot();
        Directory.CreateDirectory(Path.Combine(_sysRoot, "usr", "lib", "claude-desktop"));
        Directory.CreateDirectory(Path.Combine(_sysRoot, "usr", "share", "doc", "claude-desktop"));
        Directory.CreateDirectory(Path.Combine(_sysRoot, "usr", "share", "licenses", "antigravity-bin"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "antigravity"));

        var detectedDebAur = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            var cd = detectedDebAur.Single(h => h.Kind == HostKind.ClaudeDesktop);
            Assert.That(cd.Found, Is.True);
            Assert.That(cd.InstallMethod, Is.EqualTo(InstallMethod.Official));

            var agApp = detectedDebAur.Single(h => h.Kind == HostKind.AntigravityApp);
            Assert.That(agApp.Found, Is.True);
            Assert.That(agApp.InstallMethod, Is.EqualTo(InstallMethod.Aur));
        }

        // Case 3: Claude Desktop AppImage (~/Applications/Claude.AppImage) with zero config dirs
        ResetSysRoot();
        TouchFile(Path.Combine(_home, "Applications", "Claude.AppImage"));
        var detectedAppImage = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        var cdAppImage = detectedAppImage.Single(h => h.Kind == HostKind.ClaudeDesktop);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cdAppImage.Found, Is.True);
            Assert.That(cdAppImage.InstallMethod, Is.EqualTo(InstallMethod.AppImage));
        }
    }

    [Test]
    public void Antigravity_cli_credential_file_does_not_false_positive_antigravity_app()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        TouchFile(Path.Combine(_home, ".gemini", "config", "config.json"), "{}");
        TouchFile(Path.Combine(_configHome, "antigravity", "credential-user-scope"), "token");

        var detected = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(detected.Single(h => h.Kind == HostKind.AntigravityCli).Found, Is.True);
            Assert.That(detected.Single(h => h.Kind == HostKind.AntigravityApp).Found, Is.False);
        }
    }

    [Test]
    public void Install_is_idempotent_and_never_modifies_host_global_configs()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        TouchFile(Path.Combine(_sysRoot, "opt", "Antigravity", "antigravity"));
        Directory.CreateDirectory(Path.Combine(_sysRoot, "opt", "claude-desktop"));

        var geminiConfig = TouchFile(Path.Combine(_home, ".gemini", "config", "config.json"), "{\"sentinel\":\"gemini\"}\n");
        var geminiMcp = TouchFile(Path.Combine(_home, ".gemini", "config", "mcp_config.json"), "{\"sentinel\":\"mcp\"}\n");
        var claudeSettings = TouchFile(Path.Combine(_home, ".claude", "settings.json"), "{\"sentinel\":\"claude\"}\n");

        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());

        Assert.That(first.Count(r => r.Found), Is.EqualTo(4));
        Assert.That(first.Where(r => r.Found).All(r => r.Status == InstallStatus.Installed), Is.True);
        Assert.That(first.Where(r => !r.Found).All(r => r.Status == InstallStatus.Skipped), Is.True);

        var agPluginManifest = Path.Combine(_home, ".gemini", "config", "plugins", "subcore", "plugin.json");
        var ccPluginManifest = Path.Combine(_home, ".claude", "skills", "subcore", ".claude-plugin", "plugin.json");
        var firstAgTime = File.GetLastWriteTimeUtc(agPluginManifest);
        var firstCcTime = File.GetLastWriteTimeUtc(ccPluginManifest);

        Thread.Sleep(20);
        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(second.Where(r => r.Found).All(r => r.Status == InstallStatus.UpToDate), Is.True);
            Assert.That(second.Where(r => !r.Found).All(r => r.Status == InstallStatus.Skipped), Is.True);
            Assert.That(File.GetLastWriteTimeUtc(agPluginManifest), Is.EqualTo(firstAgTime));
            Assert.That(File.GetLastWriteTimeUtc(ccPluginManifest), Is.EqualTo(firstCcTime));
            Assert.That(File.ReadAllText(geminiConfig), Is.EqualTo("{\"sentinel\":\"gemini\"}\n"));
            Assert.That(File.ReadAllText(geminiMcp), Is.EqualTo("{\"sentinel\":\"mcp\"}\n"));
            Assert.That(File.ReadAllText(claudeSettings), Is.EqualTo("{\"sentinel\":\"claude\"}\n"));
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "skills", "subcore", "CLAUDE.md")), Is.False);
        }
    }

    [Test]
    public void Install_backs_up_claude_desktop_config_and_preserves_other_servers()
    {
        Directory.CreateDirectory(Path.Combine(_sysRoot, "opt", "claude-desktop"));
        var desktopConfig = Path.Combine(_configHome, "Claude", "claude_desktop_config.json");
        const string original = """
            {
              "theme": "dark",
              "mcpServers": {
                "other": {
                  "command": "/usr/bin/other",
                  "args": ["--flag"]
                }
              }
            }
            """;
        TouchFile(desktopConfig, original);

        var mcp = new McpServerCommand("/opt/subcore/subcore-mcp", []);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var cdFirst = first.Single(h => h.Kind == HostKind.ClaudeDesktop);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cdFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(cdFirst.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(File.ReadAllText(cdFirst.BackupPath!), Is.EqualTo(original));

            var updated = JsonDocument.Parse(File.ReadAllText(desktopConfig)).RootElement;
            Assert.That(updated.GetProperty("theme").GetString(), Is.EqualTo("dark"));
            Assert.That(updated.GetProperty("mcpServers").GetProperty("other").GetProperty("command").GetString(), Is.EqualTo("/usr/bin/other"));
            Assert.That(updated.GetProperty("mcpServers").GetProperty("subcore").GetProperty("command").GetString(), Is.EqualTo("/opt/subcore/subcore-mcp"));
        }

        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var cdSecond = second.Single(h => h.Kind == HostKind.ClaudeDesktop);
        var backupFiles = Directory.GetFiles(Path.GetDirectoryName(desktopConfig)!, "claude_desktop_config.json.bak.*");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cdSecond.Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(cdSecond.BackupPath, Is.Null);
            Assert.That(backupFiles, Has.Length.EqualTo(1));
        }
    }

    [Test]
    public void Malformed_claude_desktop_config_returns_manual_without_overwriting()
    {
        Directory.CreateDirectory(Path.Combine(_sysRoot, "opt", "claude-desktop"));
        var desktopConfig = Path.Combine(_configHome, "Claude", "claude_desktop_config.json");
        const string broken = "{ not valid json";
        TouchFile(desktopConfig, broken);

        var mcp = new McpServerCommand("/opt/subcore/subcore-mcp", []);
        var results = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var cd = results.Single(h => h.Kind == HostKind.ClaudeDesktop);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cd.Status, Is.EqualTo(InstallStatus.Manual));
            Assert.That(cd.Detail, Does.Contain(desktopConfig));
            Assert.That(File.ReadAllText(desktopConfig), Is.EqualTo(broken));
        }
    }

    [Test]
    public void Config_overrides_redirect_detection_and_plugin_paths()
    {
        var customMcp = Path.Combine(_root, "custom", "subcore-mcp");
        var ccPlugin = Path.Combine(_root, "overrides", "cc-plugin");
        var cdConfig = Path.Combine(_root, "overrides", "cd.json");
        var agPlugin = Path.Combine(_root, "overrides", "ag-plugin");

        var config = new SubcoreConfig
        {
            McpCommand = customMcp,
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride { PluginDir = ccPlugin },
                ClaudeDesktop = new HostOverride { ConfigFile = cdConfig },
                AntigravityCli = new HostOverride { PluginDir = agPlugin },
            },
        };

        var mcp = McpServerLocator.Resolve(Host(), config, baseDirectory: _root, system: FakeSystem());
        var results = HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(mcp.Command, Is.EqualTo(customMcp));
            Assert.That(mcp.Args, Is.Empty);

            Assert.That(results.Single(h => h.Kind == HostKind.ClaudeCode).Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(File.Exists(Path.Combine(ccPlugin, ".mcp.json")), Is.True);

            Assert.That(results.Single(h => h.Kind == HostKind.ClaudeDesktop).Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(File.Exists(cdConfig), Is.True);

            Assert.That(results.Single(h => h.Kind == HostKind.AntigravityCli).Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(File.Exists(Path.Combine(agPlugin, "mcp_config.json")), Is.True);

            Assert.That(results.Single(h => h.Kind == HostKind.AntigravityApp).Status, Is.EqualTo(InstallStatus.Skipped));
        }
    }

    [Test]
    public void Cli_install_json_outputs_all_four_hosts()
    {
        var ccPlugin = Path.Combine(_root, "cli", "cc");
        var cdConfig = Path.Combine(_root, "cli", "cd.json");
        var agPlugin = Path.Combine(_root, "cli", "ag");
        var codexConfig = Path.Combine(_root, "cli", "codex.toml");
        var cursorConfig = Path.Combine(_root, "cli", "cursor.json");
        var opencodeConfig = Path.Combine(_root, "cli", "opencode.json");
        var vscodeConfig = Path.Combine(_root, "cli", "vscode.json");
        var mcpBin = Path.Combine(_root, "cli", "subcore-mcp");

        var configPath = Path.Combine(_root, "subcore", "config.json");
        var config = new SubcoreConfig
        {
            McpCommand = mcpBin,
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

        var (exitCode, output) = Cli.Run(_root, "install", "--json");
        var json = JsonDocument.Parse(output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("install"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("mcp_server").GetProperty("command").GetString(), Is.EqualTo(mcpBin));
            Assert.That(json.GetProperty("hosts").GetArrayLength(), Is.EqualTo(8));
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

    private void ResetSysRoot()
    {
        if (Directory.Exists(_sysRoot))
            Directory.Delete(_sysRoot, recursive: true);
        Directory.CreateDirectory(_sysRoot);
    }

    private static string TouchFile(string path, string content = "")
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
        return path;
    }
}
