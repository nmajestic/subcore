using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class HostExpansionTests
{
    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-host-expansion-").FullName;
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
    public void Detects_codex_cursor_opencode_and_vscode_via_binaries_desktop_and_dirs()
    {
        // Case 1: PATH binaries
        TouchFile(Path.Combine(_sysRoot, "usr", "local", "bin", "codex"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "cursor"));
        TouchFile(Path.Combine(_home, ".opencode", "bin", "opencode"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "code"));

        var detected = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            var codex = detected.Single(h => h.Kind == HostKind.CodexCli);
            Assert.That(codex.Found, Is.True);
            Assert.That(codex.Id, Is.EqualTo("codex-cli"));
            Assert.That(codex.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(codex.TargetPath, Is.EqualTo(Path.Combine(_home, ".codex", "config.toml")));

            var cursor = detected.Single(h => h.Kind == HostKind.Cursor);
            Assert.That(cursor.Found, Is.True);
            Assert.That(cursor.Id, Is.EqualTo("cursor"));
            Assert.That(cursor.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(cursor.TargetPath, Is.EqualTo(Path.Combine(_home, ".cursor", "mcp.json")));

            var opencode = detected.Single(h => h.Kind == HostKind.OpenCode);
            Assert.That(opencode.Found, Is.True);
            Assert.That(opencode.Id, Is.EqualTo("opencode"));
            Assert.That(opencode.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(opencode.TargetPath, Is.EqualTo(Path.Combine(_configHome, "opencode", "opencode.json")));

            var vscode = detected.Single(h => h.Kind == HostKind.VsCode);
            Assert.That(vscode.Found, Is.True);
            Assert.That(vscode.Id, Is.EqualTo("vscode"));
            Assert.That(vscode.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(vscode.TargetPath, Is.EqualTo(Path.Combine(_configHome, "Code", "User", "mcp.json")));
        }

        // Case 2: Config directories and code-insiders / cursor.desktop without PATH binaries
        ResetEnv();
        Directory.CreateDirectory(Path.Combine(_home, ".codex"));
        TouchFile(Path.Combine(_home, ".local", "share", "applications", "cursor.desktop"), "[Desktop Entry]\nExec=/opt/Cursor/cursor.AppImage\n");
        Directory.CreateDirectory(Path.Combine(_configHome, "opencode"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "code-insiders"));

        var detectedFallback = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(detectedFallback.Single(h => h.Kind == HostKind.CodexCli).Found, Is.True);
            var cursor = detectedFallback.Single(h => h.Kind == HostKind.Cursor);
            Assert.That(cursor.Found, Is.True);
            Assert.That(cursor.InstallMethod, Is.EqualTo(InstallMethod.AppImage));
            Assert.That(detectedFallback.Single(h => h.Kind == HostKind.OpenCode).Found, Is.True);
            Assert.That(detectedFallback.Single(h => h.Kind == HostKind.VsCode).Found, Is.True);
        }

        // Case 3: Directories only for Cursor and VS Code
        ResetEnv();
        Directory.CreateDirectory(Path.Combine(_home, ".cursor"));
        Directory.CreateDirectory(Path.Combine(_configHome, "Code", "User"));

        var detectedDirs = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(detectedDirs.Single(h => h.Kind == HostKind.CodexCli).Found, Is.False);
            Assert.That(detectedDirs.Single(h => h.Kind == HostKind.Cursor).Found, Is.True);
            Assert.That(detectedDirs.Single(h => h.Kind == HostKind.OpenCode).Found, Is.False);
            Assert.That(detectedDirs.Single(h => h.Kind == HostKind.VsCode).Found, Is.True);
        }
    }

    [Test]
    public void Codex_cli_install_preserves_toml_is_idempotent_updates_and_uninstalls_cleanly()
    {
        TouchFile(Path.Combine(_sysRoot, "usr", "local", "bin", "codex"));
        var configPath = Path.Combine(_home, ".codex", "config.toml");
        const string original = """
            # User Codex settings
            model = "gpt-5"
            approval_policy = "on-request"

            [profiles.fast]
            model = "gpt-5-mini"

            [mcp_servers.other]
            command = "/usr/bin/other"
            args = [
              "--flag",
              "value"
            ]
            """;
        TouchFile(configPath, original + "\n");

        var mcp = new McpServerCommand("/usr/bin/dotnet", ["/opt/subcore/subcore-mcp.dll"]);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var codexFirst = first.Single(h => h.Kind == HostKind.CodexCli);

        var installedText = File.ReadAllText(configPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codexFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(codexFirst.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(File.ReadAllText(codexFirst.BackupPath!), Is.EqualTo(original + "\n"));

            Assert.That(installedText, Does.Contain("# User Codex settings"));
            Assert.That(installedText, Does.Contain("model = \"gpt-5\""));
            Assert.That(installedText, Does.Contain("[profiles.fast]"));
            Assert.That(installedText, Does.Contain("[mcp_servers.other]"));
            Assert.That(installedText, Does.Contain("[mcp_servers.subcore]"));
            Assert.That(installedText, Does.Contain("command = \"/usr/bin/dotnet\""));
            Assert.That(installedText, Does.Contain("args = [\"/opt/subcore/subcore-mcp.dll\"]"));

            var (readCmd, disabled) = PluginBundle.TryReadCodexServer(configPath);
            Assert.That(readCmd, Is.Not.Null);
            Assert.That(readCmd!.Command, Is.EqualTo("/usr/bin/dotnet"));
            Assert.That(readCmd.Args, Is.EqualTo(new[] { "/opt/subcore/subcore-mcp.dll" }));
            Assert.That(disabled, Is.False);
            Assert.That(PluginBundle.CodexHasServer(configPath, mcp), Is.True);
        }

        // Repeat install is idempotent and creates no second backup
        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var codexSecond = second.Single(h => h.Kind == HostKind.CodexCli);
        var backupsAfterReinstall = Directory.GetFiles(Path.GetDirectoryName(configPath)!, "config.toml.bak.*");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(codexSecond.Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(codexSecond.BackupPath, Is.Null);
            Assert.That(backupsAfterReinstall, Has.Length.EqualTo(1));
        }

        // Updating command preserves extra keys inside [mcp_servers.subcore]
        File.AppendAllText(configPath, "startup_timeout_sec = 30\n");
        var updatedMcp = new McpServerCommand("/opt/subcore/subcore-mcp", []);
        var third = HostInstaller.InstallAll(Host(), new SubcoreConfig(), updatedMcp, FakeSystem());
        var codexThird = third.Single(h => h.Kind == HostKind.CodexCli);
        var updatedText = File.ReadAllText(configPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(codexThird.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(codexThird.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(updatedText, Does.Contain("startup_timeout_sec = 30"));
            Assert.That(updatedText, Does.Contain("command = \"/opt/subcore/subcore-mcp\""));
            Assert.That(updatedText, Does.Contain("args = []"));
            Assert.That(PluginBundle.CodexHasServer(configPath, updatedMcp), Is.True);
        }

        // Uninstall removes only [mcp_servers.subcore], backs up, and preserves everything else
        var uninstallFirst = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());
        var codexUninstall = uninstallFirst.Single(e => e.Target == "codex-cli-mcp");
        var afterUninstall = File.ReadAllText(configPath);

        var uninstallSecond = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());
        var codexUninstallAgain = uninstallSecond.Single(e => e.Target == "codex-cli-mcp");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(codexUninstall.Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(codexUninstall.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(afterUninstall, Does.Contain("# User Codex settings"));
            Assert.That(afterUninstall, Does.Contain("[profiles.fast]"));
            Assert.That(afterUninstall, Does.Contain("[mcp_servers.other]"));
            Assert.That(afterUninstall, Does.Not.Contain("[mcp_servers.subcore]"));
            Assert.That(afterUninstall, Does.Not.Contain("subcore-mcp"));
            Assert.That(PluginBundle.TryReadCodexServer(configPath).Command, Is.Null);

            Assert.That(codexUninstallAgain.Status, Is.EqualTo(UninstallStatus.NotInstalled));
            Assert.That(codexUninstallAgain.BackupPath, Is.Null);
        }
    }

    [Test]
    public void Cursor_install_preserves_json_is_idempotent_and_uninstalls_cleanly()
    {
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "cursor"));
        var configPath = Path.Combine(_home, ".cursor", "mcp.json");
        const string original = """
            {
              "customKey": true,
              "mcpServers": {
                "other": {
                  "command": "/usr/bin/other",
                  "args": ["--x"]
                }
              }
            }
            """;
        TouchFile(configPath, original);

        var mcp = new McpServerCommand("/opt/subcore/subcore-mcp", []);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var cursorFirst = first.Single(h => h.Kind == HostKind.Cursor);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cursorFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(cursorFirst.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(File.ReadAllText(cursorFirst.BackupPath!), Is.EqualTo(original));

            var parsed = JsonDocument.Parse(File.ReadAllText(configPath)).RootElement;
            Assert.That(parsed.GetProperty("customKey").GetBoolean(), Is.True);
            Assert.That(parsed.GetProperty("mcpServers").GetProperty("other").GetProperty("command").GetString(), Is.EqualTo("/usr/bin/other"));
            Assert.That(parsed.GetProperty("mcpServers").GetProperty("subcore").GetProperty("command").GetString(), Is.EqualTo("/opt/subcore/subcore-mcp"));
            Assert.That(parsed.GetProperty("mcpServers").GetProperty("subcore").GetProperty("args").GetArrayLength(), Is.EqualTo(0));
        }

        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var cursorSecond = second.Single(h => h.Kind == HostKind.Cursor);
        var backups = Directory.GetFiles(Path.GetDirectoryName(configPath)!, "mcp.json.bak.*");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cursorSecond.Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(cursorSecond.BackupPath, Is.Null);
            Assert.That(backups, Has.Length.EqualTo(1));
        }

        var uninstallFirst = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());
        var cursorUninstall = uninstallFirst.Single(e => e.Target == "cursor-mcp");
        var uninstallSecond = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cursorUninstall.Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(cursorUninstall.BackupPath, Is.Not.Null.And.Exist);

            var parsed = JsonDocument.Parse(File.ReadAllText(configPath)).RootElement;
            Assert.That(parsed.GetProperty("customKey").GetBoolean(), Is.True);
            Assert.That(parsed.GetProperty("mcpServers").TryGetProperty("other", out _), Is.True);
            Assert.That(parsed.GetProperty("mcpServers").TryGetProperty("subcore", out _), Is.False);

            Assert.That(uninstallSecond.Single(e => e.Target == "cursor-mcp").Status, Is.EqualTo(UninstallStatus.NotInstalled));
        }
    }

    [Test]
    public void OpenCode_install_preserves_json_uses_local_command_array_and_uninstalls_cleanly()
    {
        TouchFile(Path.Combine(_home, ".opencode", "bin", "opencode"));
        var configPath = Path.Combine(_configHome, "opencode", "opencode.json");
        const string original = """
            {
              "$schema": "https://opencode.ai/config.json",
              "model": "anthropic/claude-sonnet",
              "mcp": {
                "other": {
                  "type": "local",
                  "command": ["/usr/bin/other", "--serve"],
                  "enabled": true
                }
              }
            }
            """;
        TouchFile(configPath, original);

        var mcp = new McpServerCommand("/usr/bin/dotnet", ["/opt/subcore/subcore-mcp.dll"]);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var ocFirst = first.Single(h => h.Kind == HostKind.OpenCode);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ocFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(ocFirst.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(File.ReadAllText(ocFirst.BackupPath!), Is.EqualTo(original));

            var parsed = JsonDocument.Parse(File.ReadAllText(configPath)).RootElement;
            Assert.That(parsed.GetProperty("$schema").GetString(), Is.EqualTo("https://opencode.ai/config.json"));
            Assert.That(parsed.GetProperty("model").GetString(), Is.EqualTo("anthropic/claude-sonnet"));
            Assert.That(parsed.GetProperty("mcp").TryGetProperty("other", out _), Is.True);

            var subcore = parsed.GetProperty("mcp").GetProperty("subcore");
            Assert.That(subcore.GetProperty("type").GetString(), Is.EqualTo("local"));
            Assert.That(subcore.GetProperty("enabled").GetBoolean(), Is.True);
            var cmdArray = subcore.GetProperty("command").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.That(cmdArray, Is.EqualTo(new[] { "/usr/bin/dotnet", "/opt/subcore/subcore-mcp.dll" }));
        }

        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var ocSecond = second.Single(h => h.Kind == HostKind.OpenCode);
        var backups = Directory.GetFiles(Path.GetDirectoryName(configPath)!, "opencode.json.bak.*");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ocSecond.Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(ocSecond.BackupPath, Is.Null);
            Assert.That(backups, Has.Length.EqualTo(1));
        }

        var uninstallFirst = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());
        var ocUninstall = uninstallFirst.Single(e => e.Target == "opencode-mcp");
        var uninstallSecond = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ocUninstall.Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(ocUninstall.BackupPath, Is.Not.Null.And.Exist);

            var parsed = JsonDocument.Parse(File.ReadAllText(configPath)).RootElement;
            Assert.That(parsed.GetProperty("model").GetString(), Is.EqualTo("anthropic/claude-sonnet"));
            Assert.That(parsed.GetProperty("mcp").TryGetProperty("other", out _), Is.True);
            Assert.That(parsed.GetProperty("mcp").TryGetProperty("subcore", out _), Is.False);

            Assert.That(uninstallSecond.Single(e => e.Target == "opencode-mcp").Status, Is.EqualTo(UninstallStatus.NotInstalled));
        }
    }

    [Test]
    public void VsCode_install_preserves_json_uses_stdio_servers_schema_and_uninstalls_cleanly()
    {
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "code"));
        var configPath = Path.Combine(_configHome, "Code", "User", "mcp.json");
        const string original = """
            {
              "inputs": [
                {
                  "id": "token",
                  "type": "promptString"
                }
              ],
              "servers": {
                "other": {
                  "type": "stdio",
                  "command": "/usr/bin/other",
                  "args": []
                }
              }
            }
            """;
        TouchFile(configPath, original);

        var mcp = new McpServerCommand("/opt/subcore/subcore-mcp", ["--stdio"]);
        var first = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var vsFirst = first.Single(h => h.Kind == HostKind.VsCode);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vsFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(vsFirst.BackupPath, Is.Not.Null.And.Exist);
            Assert.That(File.ReadAllText(vsFirst.BackupPath!), Is.EqualTo(original));

            var parsed = JsonDocument.Parse(File.ReadAllText(configPath)).RootElement;
            Assert.That(parsed.GetProperty("inputs").GetArrayLength(), Is.EqualTo(1));
            Assert.That(parsed.GetProperty("servers").TryGetProperty("other", out _), Is.True);

            var subcore = parsed.GetProperty("servers").GetProperty("subcore");
            Assert.That(subcore.GetProperty("type").GetString(), Is.EqualTo("stdio"));
            Assert.That(subcore.GetProperty("command").GetString(), Is.EqualTo("/opt/subcore/subcore-mcp"));
            var argsArray = subcore.GetProperty("args").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.That(argsArray, Is.EqualTo(new[] { "--stdio" }));
        }

        var second = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var vsSecond = second.Single(h => h.Kind == HostKind.VsCode);
        var backups = Directory.GetFiles(Path.GetDirectoryName(configPath)!, "mcp.json.bak.*");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vsSecond.Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(vsSecond.BackupPath, Is.Null);
            Assert.That(backups, Has.Length.EqualTo(1));
        }

        var uninstallFirst = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());
        var vsUninstall = uninstallFirst.Single(e => e.Target == "vscode-mcp");
        var uninstallSecond = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vsUninstall.Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(vsUninstall.BackupPath, Is.Not.Null.And.Exist);

            var parsed = JsonDocument.Parse(File.ReadAllText(configPath)).RootElement;
            Assert.That(parsed.GetProperty("inputs").GetArrayLength(), Is.EqualTo(1));
            Assert.That(parsed.GetProperty("servers").TryGetProperty("other", out _), Is.True);
            Assert.That(parsed.GetProperty("servers").TryGetProperty("subcore", out _), Is.False);

            Assert.That(uninstallSecond.Single(e => e.Target == "vscode-mcp").Status, Is.EqualTo(UninstallStatus.NotInstalled));
        }
    }

    [Test]
    public void Malformed_configs_return_manual_for_install_and_uninstall_without_overwriting()
    {
        TouchFile(Path.Combine(_sysRoot, "usr", "local", "bin", "codex"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "cursor"));
        TouchFile(Path.Combine(_home, ".opencode", "bin", "opencode"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "code"));

        var codexPath = TouchFile(Path.Combine(_home, ".codex", "config.toml"), "[mcp_servers.subcore\nbroken toml");
        var cursorPath = TouchFile(Path.Combine(_home, ".cursor", "mcp.json"), "{ invalid cursor json");
        var opencodePath = TouchFile(Path.Combine(_configHome, "opencode", "opencode.json"), "{\"mcp\": [\"not-an-object\"]}");
        var vscodePath = TouchFile(Path.Combine(_configHome, "Code", "User", "mcp.json"), "not json at all");

        var mcp = new McpServerCommand("/opt/subcore/subcore-mcp", []);
        var installResults = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem());
        var uninstallResults = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            foreach (var kind in new[] { HostKind.CodexCli, HostKind.Cursor, HostKind.OpenCode, HostKind.VsCode })
            {
                var r = installResults.Single(x => x.Kind == kind);
                Assert.That(r.Status, Is.EqualTo(InstallStatus.Manual), kind.ToString());
                Assert.That(r.BackupPath, Is.Null, kind.ToString());
            }

            Assert.That(uninstallResults.Single(e => e.Target == "codex-cli-mcp").Status, Is.EqualTo(UninstallStatus.Manual));
            Assert.That(uninstallResults.Single(e => e.Target == "cursor-mcp").Status, Is.EqualTo(UninstallStatus.Manual));
            Assert.That(uninstallResults.Single(e => e.Target == "vscode-mcp").Status, Is.EqualTo(UninstallStatus.Manual));
            // OpenCode has valid JSON with non-object "mcp" -> nothing to remove on uninstall.
            Assert.That(uninstallResults.Single(e => e.Target == "opencode-mcp").Status, Is.EqualTo(UninstallStatus.NotInstalled));

            Assert.That(File.ReadAllText(codexPath), Is.EqualTo("[mcp_servers.subcore\nbroken toml"));
            Assert.That(File.ReadAllText(cursorPath), Is.EqualTo("{ invalid cursor json"));
            Assert.That(File.ReadAllText(opencodePath), Is.EqualTo("{\"mcp\": [\"not-an-object\"]}"));
            Assert.That(File.ReadAllText(vscodePath), Is.EqualTo("not json at all"));
        }
    }

    [Test]
    public void Doctor_reports_ok_outdated_disabled_and_failing_for_new_hosts()
    {
        TouchFile(Path.Combine(_sysRoot, "usr", "local", "bin", "codex"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "cursor"));
        TouchFile(Path.Combine(_home, ".opencode", "bin", "opencode"));
        TouchFile(Path.Combine(_sysRoot, "usr", "bin", "code"));

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var config = new SubcoreConfig { McpCommand = mcpDll };
        var mcp = McpServerLocator.Resolve(Host(), config, system: FakeSystem());
        HostInstaller.InstallAll(Host(), config, mcp, FakeSystem());

        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_home, "Projects")).FullName;

        var okProbes = new DoctorProbes(
            ProbeMcp: cmd => McpStartupProbe.Probe(cmd),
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

        var reportOk = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            okProbes);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reportOk.Ok, Is.True);
            foreach (var id in new[] { "codex-cli", "cursor", "opencode", "vscode" })
            {
                var item = reportOk.Hosts.Single(h => h.Id == id);
                Assert.That(item.Found, Is.True, id);
                Assert.That(item.Registered, Is.True, id);
                Assert.That(item.UpToDate, Is.True, id);
                Assert.That(item.McpOk, Is.True, id);
                Assert.That(item.Status, Is.EqualTo(CheckStatus.Ok), $"{id}: {item.Detail}");
            }
        }

        // Disable OpenCode entry and break Codex command
        var mcpCommandJson = JsonSerializer.Serialize(mcp.Command);
        var mcpArgJson = JsonSerializer.Serialize(mcp.Args[0]);
        TouchFile(Path.Combine(_configHome, "opencode", "opencode.json"), $$"""
            {
              "mcp": {
                "subcore": {
                  "type": "local",
                  "command": [{{mcpCommandJson}}, {{mcpArgJson}}],
                  "enabled": false
                }
              }
            }
            """);

        TouchFile(Path.Combine(_home, ".codex", "config.toml"), """
            [mcp_servers.subcore]
            command = "/nonexistent/subcore-mcp-missing"
            args = []
            """);

        // Remove Cursor registration to verify not-registered Warn
        File.Delete(Path.Combine(_home, ".cursor", "mcp.json"));

        var reportIssues = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            okProbes);

        using (Assert.EnterMultipleScope())
        {
            var oc = reportIssues.Hosts.Single(h => h.Id == "opencode");
            Assert.That(oc.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(oc.Detail, Does.Contain("disabled"));

            var codex = reportIssues.Hosts.Single(h => h.Id == "codex-cli");
            Assert.That(codex.Status, Is.EqualTo(CheckStatus.Fail));
            Assert.That(codex.McpOk, Is.False);

            var cursor = reportIssues.Hosts.Single(h => h.Id == "cursor");
            Assert.That(cursor.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(cursor.Registered, Is.False);

            var vscode = reportIssues.Hosts.Single(h => h.Id == "vscode");
            Assert.That(vscode.Status, Is.EqualTo(CheckStatus.Ok));

            Assert.That(reportIssues.Ok, Is.False);
        }

        // Disabled Codex entry reports Warn (disabled) and remains idempotent under install
        TouchFile(Path.Combine(_home, ".codex", "config.toml"), $"""
            [mcp_servers.subcore]
            command = {mcpCommandJson}
            args = [{mcpArgJson}]
            enabled = false
            """);

        var reportCodexDisabled = DoctorChecker.Run(
            Host(),
            config,
            new PathOverrides(projectsDir, game.Folder, modsDir),
            FakeSystem(),
            okProbes);
        var codexInstallWhenDisabled = HostInstaller.InstallAll(Host(), config, mcp, FakeSystem())
            .Single(h => h.Kind == HostKind.CodexCli);

        using (Assert.EnterMultipleScope())
        {
            var codex = reportCodexDisabled.Hosts.Single(h => h.Id == "codex-cli");
            Assert.That(codex.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(codex.Detail, Does.Contain("disabled"));
            Assert.That(codexInstallWhenDisabled.Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(codexInstallWhenDisabled.BackupPath, Is.Null);
        }
    }

    [Test]
    public void Cli_install_print_mcp_json_outputs_valid_snippet_without_modifying_hosts()
    {
        var ccPlugin = Path.Combine(_root, "print-only", "cc");
        var codexConfig = Path.Combine(_root, "print-only", "codex.toml");
        var cursorConfig = Path.Combine(_root, "print-only", "cursor.json");
        var mcpBin = Path.Combine(_root, "print-only", "subcore-mcp");

        var configPath = Path.Combine(_root, "subcore", "config.json");
        var config = new SubcoreConfig
        {
            McpCommand = mcpBin,
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride { PluginDir = ccPlugin },
                CodexCli = new HostOverride { ConfigFile = codexConfig },
                Cursor = new HostOverride { ConfigFile = cursorConfig },
            },
        };
        config.Save(configPath);

        var (exitCode, output) = Cli.Run(_root, "install", "--print-mcp-json");
        var doc = JsonDocument.Parse(output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            var subcore = doc.GetProperty("mcpServers").GetProperty("subcore");
            Assert.That(subcore.GetProperty("command").GetString(), Is.EqualTo(mcpBin));
            Assert.That(subcore.GetProperty("args").GetArrayLength(), Is.EqualTo(0));

            Assert.That(Directory.Exists(ccPlugin), Is.False);
            Assert.That(File.Exists(codexConfig), Is.False);
            Assert.That(File.Exists(cursorConfig), Is.False);
        }
    }

    [Test]
    public void Config_overrides_support_all_new_hosts_and_round_trip_through_config_json()
    {
        var codexPath = Path.Combine(_root, "ovr", "codex.toml");
        var cursorPath = Path.Combine(_root, "ovr", "cursor.json");
        var opencodePath = Path.Combine(_root, "ovr", "opencode.json");
        var vscodePath = Path.Combine(_root, "ovr", "vscode.json");

        var configPath = Path.Combine(_configHome, "subcore", "config.json");
        var config = new SubcoreConfig
        {
            McpCommand = "/opt/subcore/subcore-mcp",
            Hosts = new HostOverridesConfig
            {
                CodexCli = new HostOverride { ConfigFile = codexPath },
                Cursor = new HostOverride { ConfigFile = cursorPath },
                OpenCode = new HostOverride { ConfigFile = opencodePath },
                VsCode = new HostOverride { ConfigFile = vscodePath },
            },
        };
        config.Save(configPath);

        var loaded = SubcoreConfig.Load(configPath);
        var mcp = McpServerLocator.Resolve(Host(), loaded, baseDirectory: _root, system: FakeSystem());
        var results = HostInstaller.InstallAll(Host(), loaded, mcp, FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(results.Single(h => h.Kind == HostKind.CodexCli).Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(results.Single(h => h.Kind == HostKind.Cursor).Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(results.Single(h => h.Kind == HostKind.OpenCode).Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(results.Single(h => h.Kind == HostKind.VsCode).Status, Is.EqualTo(InstallStatus.Installed));

            Assert.That(File.Exists(codexPath), Is.True);
            Assert.That(File.Exists(cursorPath), Is.True);
            Assert.That(File.Exists(opencodePath), Is.True);
            Assert.That(File.Exists(vscodePath), Is.True);
        }
    }

    [Test]
    public void Codex_toml_rejects_invalid_unicode_escapes_root_inline_table_and_duplicate_keys_and_preserves_following_table_comments()
    {
        TouchFile(Path.Combine(_sysRoot, "usr", "local", "bin", "codex"));
        var mcp = new McpServerCommand("/opt/subcore/subcore-mcp", []);
        var codexPath = Path.Combine(_home, ".codex", "config.toml");

        // 1. Out-of-range \U, surrogate \u, root inline table, and duplicate keys must return Manual without modifying the file.
        foreach (var badToml in new[]
        {
            "[mcp_servers.subcore]\ncommand = \"\\U99999999\"\nargs = []\n",
            "[mcp_servers.subcore]\ncommand = \"\\uD800\"\nargs = []\n",
            "mcp_servers = { other = { command = \"other\", args = [] } }\n",
            "[mcp_servers.subcore]\ncommand = \"first\"\ncommand = \"second\"\nargs = []\n",
        })
        {
            TouchFile(codexPath, badToml);
            var install = HostInstaller.InstallAll(Host(), new SubcoreConfig(), mcp, FakeSystem())
                .Single(h => h.Kind == HostKind.CodexCli);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(install.Status, Is.EqualTo(InstallStatus.Manual), badToml);
                Assert.That(File.ReadAllText(codexPath), Is.EqualTo(badToml), badToml);
            }

            if (!badToml.Contains("command = \"second\"", StringComparison.Ordinal))
            {
                var uninstall = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem())
                    .Single(e => e.Target == "codex-cli-mcp");
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(uninstall.Status, Is.EqualTo(UninstallStatus.Manual), badToml);
                    Assert.That(File.ReadAllText(codexPath), Is.EqualTo(badToml), badToml);
                }
            }
        }

        // 2. Removing [mcp_servers.subcore] must preserve comments directly above the following [table].
        var withFollowingComments = """
            [mcp_servers.subcore]
            command = "/opt/subcore/subcore-mcp"
            args = []

            # Keep this comment attached to other server
            # Second comment line
            [mcp_servers.other]
            command = "other-mcp"
            """;
        TouchFile(codexPath, withFollowingComments + "\n");

        var removeResult = HostUninstaller.UninstallAll(Host(), new SubcoreConfig(), purge: false, FakeSystem())
            .Single(e => e.Target == "codex-cli-mcp");
        var cleaned = File.ReadAllText(codexPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(removeResult.Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(cleaned, Does.Not.Contain("[mcp_servers.subcore]"));
            Assert.That(cleaned, Does.Contain("# Keep this comment attached to other server"));
            Assert.That(cleaned, Does.Contain("# Second comment line"));
            Assert.That(cleaned, Does.Contain("[mcp_servers.other]"));
        }
    }

    [Test]
    public void Detects_t3_code_across_linux_signals_and_install_methods()
    {
        // 1. Official ~/.t3/bin/t3 without AUR markers
        var officialBin = TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));
        var official = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem())
            .Single(h => h.Kind == HostKind.T3Code);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(official.Found, Is.True);
            Assert.That(official.Id, Is.EqualTo("t3-code"));
            Assert.That(official.DisplayName, Is.EqualTo("T3 Code"));
            Assert.That(official.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(official.BinaryPath, Is.EqualTo(officialBin));
            Assert.That(official.TargetPath, Is.EqualTo(Path.Combine(_home, ".t3", "userdata", "settings.json")));
            Assert.That(official.SecondaryTargetPath, Is.EqualTo(Path.Combine(_home, ".agents", "skills", "subcore")));
        }

        // 2. AUR takes precedence when ~/.local/bin/t3 symlinks to ~/.t3/bin/t3 AND /opt/t3code-bin or license exists
        var localT3 = Path.Combine(_home, ".local", "bin", "t3");
        Directory.CreateDirectory(Path.GetDirectoryName(localT3)!);
        File.CreateSymbolicLink(localT3, officialBin);
        Directory.CreateDirectory(Path.Combine(_sysRoot, "opt", "t3code-bin"));
        Directory.CreateDirectory(Path.Combine(_sysRoot, "usr", "share", "licenses", "t3code-bin"));
        var aur = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem())
            .Single(h => h.Kind == HostKind.T3Code);
        Assert.That(aur.InstallMethod, Is.EqualTo(InstallMethod.Aur));

        // 3. AppImage detection
        ResetEnv();
        var appImage = TouchFile(Path.Combine(_home, "Applications", "T3Code-0.1.16.AppImage"));
        var appImageHost = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem())
            .Single(h => h.Kind == HostKind.T3Code);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(appImageHost.Found, Is.True);
            Assert.That(appImageHost.InstallMethod, Is.EqualTo(InstallMethod.AppImage));
            Assert.That(appImageHost.BinaryPath, Is.EqualTo(appImage));
        }

        // 4. Tarball under /opt/t3code without AUR markers + desktop entry
        ResetEnv();
        var tarballBin = TouchFile(Path.Combine(_sysRoot, "opt", "t3code", "t3code"));
        TouchFile(
            Path.Combine(_home, ".local", "share", "applications", "com.t3tools.T3Code.desktop"),
            $"[Desktop Entry]\nExec={tarballBin} %U\n");
        var tarballHost = HostDetector.DetectAll(Host(), new SubcoreConfig(), FakeSystem())
            .Single(h => h.Kind == HostKind.T3Code);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tarballHost.Found, Is.True);
            Assert.That(tarballHost.InstallMethod, Is.EqualTo(InstallMethod.Tarball));
        }

        // 5. State dir (T3CODE_HOME/userdata) + hosts.t3_code config overrides roundtrip
        ResetEnv();
        var customT3Home = Path.Combine(_root, "custom-t3");
        Directory.CreateDirectory(Path.Combine(customT3Home, "userdata"));
        var envHost = Host(new Dictionary<string, string> { ["T3CODE_HOME"] = customT3Home });
        var stateDetected = HostDetector.DetectAll(envHost, new SubcoreConfig(), FakeSystem())
            .Single(h => h.Kind == HostKind.T3Code);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(stateDetected.Found, Is.True);
            Assert.That(stateDetected.TargetPath, Is.EqualTo(Path.Combine(customT3Home, "userdata", "settings.json")));
        }

        var configPath = SubcoreConfig.FilePath(Host());
        var customBin = TouchFile(Path.Combine(_root, "custom-bin", "t3"));
        var customSettings = Path.Combine(_root, "custom-settings", "settings.json");
        var customPluginDir = Path.Combine(_root, "custom-plugin");
        var cfg = new SubcoreConfig
        {
            Hosts = new HostOverridesConfig
            {
                T3Code = new HostOverride
                {
                    Binary = customBin,
                    ConfigFile = customSettings,
                    PluginDir = customPluginDir,
                },
            },
        };
        cfg.Save(configPath);
        Assert.That(File.ReadAllText(configPath), Does.Contain("\"t3_code\""));
        var loaded = SubcoreConfig.Load(configPath);
        var overrideHost = HostDetector.DetectAll(Host(), loaded, FakeSystem())
            .Single(h => h.Kind == HostKind.T3Code);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(overrideHost.Found, Is.True);
            Assert.That(overrideHost.BinaryPath, Is.EqualTo(customBin));
            Assert.That(overrideHost.TargetPath, Is.EqualTo(customSettings));
            Assert.That(overrideHost.SecondaryTargetPath, Is.EqualTo(customPluginDir));
            Assert.That(overrideHost.DetectedBy, Is.EqualTo("config override"));
        }
    }

    [Test]
    public void Detects_t3_code_on_windows_with_t3_cmd_and_t3code_home()
    {
        var winHome = Path.Combine(_root, "win-user");
        var t3Home = Path.Combine(_root, "win-t3-home");
        var t3Cmd = TouchFile(Path.Combine(t3Home, "bin", "t3.cmd"), "@echo off\r\n");

        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = winHome,
            ["APPDATA"] = Path.Combine(winHome, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(winHome, "AppData", "Local"),
            ["ProgramFiles"] = Path.Combine(_root, "Program Files"),
            ["T3CODE_HOME"] = t3Home,
            ["PATH"] = string.Empty,
        };
        var winHost = new HostEnvironment(winHome, name => vars.GetValueOrDefault(name)) { IsWindows = true };
        var detected = HostDetector.DetectAll(winHost, new SubcoreConfig())
            .Single(h => h.Kind == HostKind.T3Code);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(detected.Found, Is.True);
            Assert.That(detected.InstallMethod, Is.EqualTo(InstallMethod.Official));
            Assert.That(detected.BinaryPath, Is.EqualTo(t3Cmd));
            Assert.That(detected.TargetPath, Is.EqualTo(Path.Combine(t3Home, "userdata", "settings.json")));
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

    private void ResetEnv()
    {
        if (Directory.Exists(_home))
            Directory.Delete(_home, recursive: true);
        if (Directory.Exists(_sysRoot))
            Directory.Delete(_sysRoot, recursive: true);
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_configHome);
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
