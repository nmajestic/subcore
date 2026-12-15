using System.Text.Json;
using Hex1b;
using Hex1b.Automation;
using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Mods;

namespace Subcore.Tests.Tui;

public class ConfigTuiAiHostsAndSyncTests
{
    [Test]
    public async Task AiHostsTab_lists_all_9_hosts_with_live_detection_and_drift_badges()
    {
        await using var harness = CreateIsolatedGlobalHarness();

        // Create an OpenCode config dir inside the isolated temp dir so OpenCode is detected as [not registered].
        var openCodeDir = Path.Combine(harness.Host.ConfigHome, "opencode");
        Directory.CreateDirectory(openCodeDir);
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("AI Hosts (9)");
        await harness.Automator.WaitUntilTextAsync("Claude Code [not found]");
        await harness.Automator.WaitUntilTextAsync("Claude Desktop [not found]");
        await harness.Automator.WaitUntilTextAsync("Antigravity App [not found]");
        await harness.Automator.WaitUntilTextAsync("Antigravity CLI [not found]");
        await harness.Automator.WaitUntilTextAsync("Codex CLI [not found]");
        await harness.Automator.WaitUntilTextAsync("Cursor [not found]");
        await harness.Automator.WaitUntilTextAsync("OpenCode [not registered]");
        await harness.Automator.WaitUntilTextAsync("VS Code [not found]");
        await harness.Automator.WaitUntilTextAsync("T3 Code [not found]");

        // Install OpenCode with a stale MCP command so it reports [drift].
        var openCodeConfigPath = Path.Combine(openCodeDir, "opencode.json");
        var staleMcp = new McpServerCommand(Path.Combine(harness.TempDir, "old-subcore-mcp"), []);
        HostInstaller.InstallAll(harness.Host, harness.State.DraftConfig, staleMcp, harness.System);

        var currentMcpPath = Path.Combine(harness.TempDir, "new-subcore-mcp");
        harness.State.UpdateGlobal(c => c with { McpCommand = currentMcpPath });
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("OpenCode [drift]");
        Assert.That(File.Exists(openCodeConfigPath), Is.True);

        // Now install with the matching MCP command so OpenCode reports [synced].
        HostInstaller.InstallAll(harness.Host, harness.State.DraftConfig, new McpServerCommand(currentMcpPath, []), harness.System);
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("OpenCode [synced]");
    }

    [Test]
    public async Task AiHostsTab_edits_mcp_command_and_host_overrides_saves_and_resets_to_default()
    {
        await using var harness = CreateIsolatedGlobalHarness();

        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");

        var customMcp = Path.Combine(harness.TempDir, "custom-mcp");
        var customBin = Path.Combine(harness.TempDir, "custom-claude");
        var customPluginDir = Path.Combine(harness.TempDir, "custom-plugin");

        // Tab from TabPanel tab bar into mcp_command TextBox.
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync(customMcp);
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        // Tab past Reset mcp_command, Save & Sync, Save Only, and Host List to reach binary TextBox.
        await harness.Automator.TabAsync(); // Reset mcp_command
        await harness.Automator.TabAsync(); // Save & Sync Hosts (S)
        await harness.Automator.TabAsync(); // Save Only (s)
        await harness.Automator.TabAsync(); // Host List
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // binary TextBox
        await harness.Automator.TypeAsync(customBin);

        await harness.Automator.TabAsync(); // plugin_dir TextBox
        await harness.Automator.TypeAsync(customPluginDir);

        await harness.Automator.TabAsync(); // Apply Override button
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Claude Code [not registered] [*]");

        // Save via Ctrl+S (global binding works regardless of focus).
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.McpCommand, Is.EqualTo(customMcp));
        Assert.That(saved.Hosts?.ClaudeCode, Is.Not.Null);
        Assert.That(saved.Hosts!.ClaudeCode!.Binary, Is.EqualTo(customBin));
        Assert.That(saved.Hosts.ClaudeCode.PluginDir, Is.EqualTo(customPluginDir));

        // Tab from TabPanel to Reset Host to Default button and activate it.
        for (var i = 0; i < 10; i++)
            await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Reset Claude Code to default");
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");

        var afterReset = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(afterReset.Hosts, Is.Null);
    }

    [Test]
    public async Task AiHostsTab_typing_binary_updates_draft_immediately_persists_on_ctrl_s_and_preserves_host_selection_across_tabs()
    {
        await using var harness = CreateIsolatedGlobalHarness(tabs: [new AiHostsTab(), new PathsTab()]);

        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");

        // Tab from TabPanel tab bar to Host List, select Claude Desktop, and verify tab switch preserves selection.
        for (var i = 0; i < 5; i++)
            await harness.Automator.TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Desktop");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Paths (4)");

        await harness.Automator.KeyAsync(Hex1bKey.D1);
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Desktop");

        // Return to Claude Code and tab to binary TextBox.
        await harness.Automator.UpAsync();
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // binary TextBox

        await harness.Automator.TypeAsync("/usr/bin/my-claude");

        // Live update marks draft dirty and shows [unsaved] without clicking Apply Override.
        await harness.Automator.WaitUntilTextAsync("[unsaved]");
        Assert.That(harness.State.IsDirty, Is.True);
        Assert.That(harness.State.DraftConfig.Hosts?.ClaudeCode?.Binary, Is.EqualTo("/usr/bin/my-claude"));

        // Ctrl+Q prompts for unsaved changes; Esc cancels back to the editor.
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.Q);
        await harness.Automator.WaitUntilTextAsync("You have unsaved changes. Discard and quit?");
        await harness.Automator.EscapeAsync();
        await harness.Automator.WaitUntilNoTextAsync("You have unsaved changes. Discard and quit?");

        // Ctrl+S persists the typed override to disk without clicking Apply Override.
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Hosts?.ClaudeCode?.Binary, Is.EqualTo("/usr/bin/my-claude"));
    }

    [Test]
    public async Task SaveAndSyncFlow_in_global_mode_installs_detected_hosts_and_shows_summary_modal()
    {
        var fakeMcp = "custom-subcore-mcp";
        await using var harness = CreateIsolatedGlobalHarness(new SubcoreConfig { McpCommand = fakeMcp });
        harness.State.SaveAndSyncHandler = SaveAndSyncFlow.Execute;

        var openCodeDir = Path.Combine(harness.Host.ConfigHome, "opencode");
        Directory.CreateDirectory(openCodeDir);
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("OpenCode [not registered]");

        // Move focus off the TabPanel tab bar onto the Save & Sync Hosts button and trigger Shift+S.
        await harness.Automator.TabAsync(); // mcp_command TextBox
        await harness.Automator.TabAsync(); // Reset mcp_command
        await harness.Automator.TabAsync(); // Save & Sync Hosts (S)
        await harness.Automator.Shift().KeyAsync(Hex1bKey.S);

        await harness.Automator.WaitUntilTextAsync("Host Sync Summary");
        await harness.Automator.WaitUntilTextAsync("Saved & synced hosts: 1 updated");
        await harness.Automator.WaitUntilTextAsync("- OpenCode: installed");

        await harness.Automator.EscapeAsync();
        await harness.Automator.WaitUntilNoTextAsync("Host Sync Summary");
        await harness.Automator.WaitUntilTextAsync("OpenCode [synced]");

        var openCodeConfigPath = Path.Combine(openCodeDir, "opencode.json");
        Assert.That(File.Exists(openCodeConfigPath), Is.True);
        var json = JsonDocument.Parse(File.ReadAllText(openCodeConfigPath)).RootElement;
        var commandArr = json.GetProperty("mcp").GetProperty("subcore").GetProperty("command");
        Assert.That(commandArr[0].GetString(), Does.EndWith(fakeMcp));
    }

    [Test]
    public void SaveAndSyncFlow_in_mod_mode_updates_subcore_json_and_syncs_agents_md()
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-tui-mod-sync-").FullName;
        try
        {
            var (host, system) = CreateIsolatedEnvironment(tempDir);
            var globalPath = SubcoreConfig.FilePath(host);
            var modDir = Path.Combine(tempDir, "mods", "TestSyncMod");
            Directory.CreateDirectory(Path.Combine(modDir, "About"));
            File.WriteAllText(
                Path.Combine(modDir, "About", "About.xml"),
                """
                <ModMetaData>
                  <name>Test Sync Mod</name>
                  <author>Tester</author>
                  <packageId>tester.testsyncmod</packageId>
                  <supportedVersions>
                    <li>1.7</li>
                  </supportedVersions>
                </ModMetaData>
                """);
            var agentsPath = Path.Combine(modDir, "AGENTS.md");
            File.WriteAllText(agentsPath, "# Custom Notes\n");

            var modConfigPath = Path.Combine(modDir, ModConfig.FileName);
            var state = ConfigTuiState.CreateMod(
                host,
                globalPath,
                new SubcoreConfig(),
                modDir,
                modConfigPath,
                new ModConfig(),
                system);
            state.SaveAndSyncHandler = SaveAndSyncFlow.Execute;

            state.UpdateMod(m => m with { Folder = "CustomSyncFolder" });

            var saved = state.TrySaveAndSync(out var error);
            Assert.That(saved, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(state.LastSyncOutcome, Is.Not.Null);
            Assert.That(state.LastSyncOutcome!.Ok, Is.True);
            Assert.That(state.LastSyncOutcome.Summary, Does.Contain("synced AGENTS.md"));

            var savedMod = ModConfig.Load(modConfigPath);
            Assert.That(savedMod.Folder, Is.EqualTo("CustomSyncFolder"));

            var agentsText = File.ReadAllText(agentsPath);
            Assert.That(agentsText, Does.Contain("<!-- subcore:agents:start -->"));
            Assert.That(agentsText, Does.Contain("tester.testsyncmod"));
            Assert.That(agentsText, Does.Contain("# Custom Notes"));
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Test]
    public async Task AiHostsTab_renders_cleanly_with_malformed_mcp_command_and_binary_paths()
    {
        var malformedConfig = new SubcoreConfig
        {
            McpCommand = "/tmp/bad\0path",
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride { Binary = "/tmp/bad\0path" },
            },
        };

        await using var harness = CreateIsolatedGlobalHarness(malformedConfig);

        await harness.Automator.WaitUntilTextAsync("AI Hosts (9)");
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");
        Assert.That(harness.RunTask.IsFaulted, Is.False);
    }

    [Test]
    public async Task SaveAndSyncFlow_with_malformed_mcp_command_returns_error_modal_instead_of_crashing()
    {
        var malformedConfig = new SubcoreConfig
        {
            McpCommand = "/tmp/bad\0path",
        };

        await using var harness = CreateIsolatedGlobalHarness(malformedConfig);
        harness.State.SaveAndSyncHandler = SaveAndSyncFlow.Execute;

        await harness.Automator.WaitUntilTextAsync("AI Hosts (9)");

        // Move focus off TabPanel to Save & Sync Hosts button and trigger Shift+S.
        await harness.Automator.TabAsync(); // mcp_command TextBox
        await harness.Automator.TabAsync(); // Reset mcp_command
        await harness.Automator.TabAsync(); // Save & Sync Hosts (S)
        await harness.Automator.Shift().KeyAsync(Hex1bKey.S);

        await harness.Automator.WaitUntilTextAsync("Host Sync Summary");
        await harness.Automator.WaitUntilTextAsync("Saved config, but host sync failed:");
        Assert.That(harness.State.LastSyncOutcome, Is.Not.Null);
        Assert.That(harness.State.LastSyncOutcome!.Ok, Is.False);
        Assert.That(harness.RunTask.IsFaulted, Is.False);
    }

    [Test]
    public async Task AiHostsTab_switching_to_configured_host_positions_cursor_at_end_for_appending()
    {
        var config = new SubcoreConfig
        {
            Hosts = new HostOverridesConfig
            {
                ClaudeDesktop = new HostOverride { Binary = "/usr/bin/claude-desktop" },
            },
        };

        await using var harness = CreateIsolatedGlobalHarness(config);

        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");

        // Tab from TabPanel tab bar to Host List and switch from empty Claude Code to configured Claude Desktop.
        for (var i = 0; i < 5; i++)
            await harness.Automator.TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Desktop");

        // Tab past VScrollPanel into binary TextBox and type; text must append at the end.
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // binary TextBox
        await harness.Automator.TypeAsync("-v2");

        await harness.Automator.WaitUntilTextAsync("[unsaved]");
        Assert.That(harness.State.DraftConfig.Hosts?.ClaudeDesktop?.Binary, Is.EqualTo("/usr/bin/claude-desktop-v2"));
    }

    [Test]
    public async Task AiHostsTab_renders_cleanly_at_80x24()
    {
        await using var harness = CreateIsolatedGlobalHarness(width: 80, height: 24);

        await harness.Automator.WaitUntilTextAsync("AI Hosts (9)");
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");

        // Switch to T3 Code (has both plugin_dir and config_file) and verify 80x24 renders cleanly.
        for (var i = 0; i < 5; i++)
            await harness.Automator.TabAsync();
        for (var i = 0; i < 8; i++)
            await harness.Automator.DownAsync();

        await harness.Automator.WaitUntilTextAsync("Host Details: T3 Code");
        Assert.That(harness.RunTask.IsFaulted, Is.False);
    }

    private static IsolatedGlobalHarness CreateIsolatedGlobalHarness(
        SubcoreConfig? config = null,
        IReadOnlyList<IConfigTuiTab>? tabs = null,
        int width = 120,
        int height = 36)
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-tui-hosts-test-").FullName;
        var (host, system) = CreateIsolatedEnvironment(tempDir);
        var configPath = SubcoreConfig.FilePath(host);
        var state = ConfigTuiState.CreateGlobal(host, configPath, config ?? new SubcoreConfig(), system);
        var terminal = ConfigTuiApp.BuildHeadlessTerminal(state, width: width, height: height, tabs: tabs ?? [new AiHostsTab()]);
        return new IsolatedGlobalHarness(tempDir, host, system, state, terminal);
    }

    private static (HostEnvironment Host, SystemPaths System) CreateIsolatedEnvironment(string tempDir)
    {
        var home = Path.Combine(tempDir, "home");
        var xdgConfig = Path.Combine(tempDir, "xdg-config");
        var appData = Path.Combine(tempDir, "appdata");
        var localAppData = Path.Combine(tempDir, "localappdata");
        var xdgCache = Path.Combine(tempDir, "xdg-cache");
        var programFiles = Path.Combine(tempDir, "program-files");
        var emptyBin = Path.Combine(tempDir, "sys-bin");
        var emptyApps = Path.Combine(tempDir, "sys-apps");

        Directory.CreateDirectory(home);
        Directory.CreateDirectory(xdgConfig);
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);
        Directory.CreateDirectory(xdgCache);
        Directory.CreateDirectory(programFiles);
        Directory.CreateDirectory(emptyBin);
        Directory.CreateDirectory(emptyApps);

        var host = new HostEnvironment(
            home,
            name => name switch
            {
                "HOME" => home,
                "USERPROFILE" => home,
                "XDG_CONFIG_HOME" => xdgConfig,
                "APPDATA" => appData,
                "LOCALAPPDATA" => localAppData,
                "XDG_CACHE_HOME" => xdgCache,
                "ProgramFiles" => programFiles,
                "ProgramFiles(x86)" => programFiles,
                _ => null,
            });

        var system = new SystemPaths(
            PathDirs: [emptyBin],
            ApplicationDirs: [emptyApps],
            OptDir: Path.Combine(tempDir, "opt"),
            UsrBinDir: emptyBin,
            UsrLocalBinDir: emptyBin,
            UsrLibDir: Path.Combine(tempDir, "usr-lib"),
            UsrShareDocDir: Path.Combine(tempDir, "usr-doc"),
            UsrShareLicensesDir: Path.Combine(tempDir, "usr-lic"),
            EtcDir: Path.Combine(tempDir, "etc"));

        return (host, system);
    }

    private sealed class IsolatedGlobalHarness : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();

        public IsolatedGlobalHarness(
            string tempDir,
            HostEnvironment host,
            SystemPaths system,
            ConfigTuiState state,
            Hex1bTerminal terminal)
        {
            TempDir = tempDir;
            Host = host;
            System = system;
            State = state;
            Terminal = terminal;
            Automator = new Hex1bTerminalAutomator(terminal, defaultTimeout: TimeSpan.FromSeconds(5));
            RunTask = terminal.RunAsync(_cts.Token);
        }

        public string TempDir { get; }

        public HostEnvironment Host { get; }

        public SystemPaths System { get; }

        public ConfigTuiState State { get; }

        public Hex1bTerminal Terminal { get; }

        public Hex1bTerminalAutomator Automator { get; }

        public Task RunTask { get; }

        public async ValueTask DisposeAsync()
        {
            if (!RunTask.IsCompleted)
            {
                await _cts.CancelAsync();
                try
                {
                    await RunTask.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (OperationCanceledException)
                {
                }
            }

            await Terminal.DisposeAsync();
            _cts.Dispose();

            try
            {
                if (Directory.Exists(TempDir))
                    Directory.Delete(TempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
