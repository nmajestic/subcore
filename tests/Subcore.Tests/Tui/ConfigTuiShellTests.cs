using System.CommandLine;
using System.Text.Json;
using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli;
using Subcore.Cli.Commands;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Tests.Tui;

[NonParallelizable]
public class ConfigTuiShellTests
{
    private readonly Dictionary<string, string?> _savedEnv = new(StringComparer.Ordinal);
    private Func<bool>? _savedIsInteractiveTty;
    private Func<ConfigTuiState, int>? _savedRunTuiOverride;
    private TextWriter? _savedConsoleOut;
    private string? _tempDir;

    [SetUp]
    public void SetUp()
    {
        _savedIsInteractiveTty = ConfigCommand.IsInteractiveTty;
        _savedRunTuiOverride = ConfigCommand.RunTuiOverride;
        _savedConsoleOut = Console.Out;
    }

    [TearDown]
    public void TearDown()
    {
        if (_savedIsInteractiveTty is not null)
            ConfigCommand.IsInteractiveTty = _savedIsInteractiveTty;
        ConfigCommand.RunTuiOverride = _savedRunTuiOverride;

        if (_savedConsoleOut is not null)
            Console.SetOut(_savedConsoleOut);

        foreach (var (key, value) in _savedEnv)
            Environment.SetEnvironmentVariable(key, value);
        _savedEnv.Clear();

        if (_tempDir is not null && Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
            }

            _tempDir = null;
        }
    }

    [Test]
    public async Task Shell_renders_all_four_tabs_status_footer_and_keybinding_hints()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Subcore Config");
        await harness.Automator.WaitUntilTextAsync("Model Roles");
        await harness.Automator.WaitUntilTextAsync("Paths");
        await harness.Automator.WaitUntilTextAsync("Test Profiles");
        await harness.Automator.WaitUntilTextAsync("AI Hosts");
        await harness.Automator.WaitUntilTextAsync("Ready");
        await harness.Automator.WaitUntilTextAsync("1-4: Tabs");
        await harness.Automator.WaitUntilTextAsync("Ctrl+Q: Quit");
    }

    [Test]
    public async Task Keyboard_tab_switching_updates_active_tab_and_screen_content()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Model Routing Disabled (opt-in)");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Paths (4)");
        Assert.That(harness.State.ActiveTabIndex, Is.EqualTo(1));

        await harness.Automator.KeyAsync(Hex1bKey.D3);
        await harness.Automator.WaitUntilTextAsync("default\" works implicitly");
        Assert.That(harness.State.ActiveTabIndex, Is.EqualTo(2));

        await harness.Automator.KeyAsync(Hex1bKey.D4);
        await harness.Automator.WaitUntilTextAsync("mcp_command:");
        Assert.That(harness.State.ActiveTabIndex, Is.EqualTo(3));

        await harness.Automator.KeyAsync(Hex1bKey.D1);
        await harness.Automator.WaitUntilTextAsync("Model Routing Disabled (opt-in)");
        Assert.That(harness.State.ActiveTabIndex, Is.EqualTo(0));
    }

    [Test]
    public async Task Compact_terminal_dimensions_render_and_exit_cleanly()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(width: 90, height: 26);

        await harness.Automator.WaitUntilTextAsync("Subcore Config");
        await harness.Automator.WaitUntilTextAsync("Model Roles");
        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Paths (4)");
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.Q);

        await harness.WaitForExitAsync();
        Assert.That(harness.RunTask.IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public async Task Default_mod_view_renders_and_exits_cleanly()
    {
        await using var harness = ConfigTuiTestHarness.StartMod();

        await harness.Automator.WaitUntilTextAsync("Subcore Mod Config");
        await harness.Automator.WaitUntilTextAsync("Mod Settings");
        await harness.Automator.WaitUntilTextAsync("Model Overrides");
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.Q);

        await harness.WaitForExitAsync();
        Assert.That(harness.RunTask.IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public async Task Pressing_q_on_clean_state_exits_immediately_without_discard_modal()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Subcore Config");
        await harness.Automator.KeyAsync(Hex1bKey.Q);

        await harness.WaitForExitAsync();
        Assert.That(harness.RunTask.IsCompletedSuccessfully, Is.True);
        Assert.That(harness.State.ConfirmingDiscard, Is.False);
    }

    [Test]
    public async Task Dirty_state_shows_unsaved_badge_prompts_on_quit_cancels_on_escape_and_discards_on_y()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Ready");

        harness.State.UpdateGlobal(c => c with { ProjectsDir = "/tmp/my-mods" });
        harness.State.Invalidate?.Invoke();
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        await harness.Automator.KeyAsync(Hex1bKey.Q);
        await harness.Automator.WaitUntilTextAsync("Unsaved Changes");
        await harness.Automator.WaitUntilTextAsync("Discard and quit?");

        await harness.Automator.EscapeAsync();
        await harness.Automator.WaitUntilNoTextAsync("Unsaved Changes");
        Assert.That(harness.RunTask.IsCompleted, Is.False);
        Assert.That(harness.State.ConfirmingDiscard, Is.False);

        await harness.Automator.KeyAsync(Hex1bKey.Q);
        await harness.Automator.WaitUntilTextAsync("Unsaved Changes");
        await harness.Automator.KeyAsync(Hex1bKey.Y);

        await harness.WaitForExitAsync();
        Assert.That(harness.RunTask.IsCompletedSuccessfully, Is.True);
        Assert.That(File.Exists(harness.State.GlobalConfigPath), Is.False);
    }

    [Test]
    public async Task Pressing_s_and_ctrl_s_atomically_saves_valid_draft_and_clears_dirty()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Ready");

        harness.State.UpdateGlobal(c => c with { ProjectsDir = "/tmp/projects-1" });
        harness.State.Invalidate?.Invoke();
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        await harness.Automator.KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");

        var saved1 = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved1.ProjectsDir, Is.EqualTo("/tmp/projects-1"));
        Assert.That(harness.State.IsDirty, Is.False);

        harness.State.UpdateGlobal(c => c with { ProjectsDir = "/tmp/projects-2" });
        harness.State.Invalidate?.Invoke();
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");

        var saved2 = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved2.ProjectsDir, Is.EqualTo("/tmp/projects-2"));
        Assert.That(harness.State.IsDirty, Is.False);
    }

    [Test]
    public async Task Pressing_ctrl_c_cleanly_exits_the_app()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Subcore Config");
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.C);

        await harness.WaitForExitAsync();
        Assert.That(harness.RunTask.IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public async Task Validation_errors_prevent_saving_and_display_error_in_footer()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        await harness.Automator.WaitUntilTextAsync("Ready");

        harness.State.UpdateGlobal(c => c with
        {
            Profiles = new Dictionary<string, ProfileConfig>
            {
                ["Invalid Profile!"] = new ProfileConfig(),
            },
        });
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("ERROR:");
        await harness.Automator.WaitUntilTextAsync("not a valid profile name");

        await harness.Automator.KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("ERROR:");

        Assert.That(File.Exists(harness.State.GlobalConfigPath), Is.False);
        Assert.That(harness.State.IsDirty, Is.True);
    }

    [Test]
    public void ConfigCommand_dispatches_tui_only_on_interactive_tty_without_json_and_never_for_show()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-config-dispatch-").FullName;
        SetEnv("XDG_CONFIG_HOME", _tempDir);
        SetEnv("XDG_CACHE_HOME", _tempDir);
        SetEnv("APPDATA", _tempDir);
        SetEnv("LOCALAPPDATA", _tempDir);

        var modDir = Path.Combine(_tempDir, "TestMod");
        Directory.CreateDirectory(modDir);

        // 1. Non-TTY falls back to RunShow and never launches TUI.
        var tuiCalls = 0;
        ConfigCommand.IsInteractiveTty = () => false;
        ConfigCommand.RunTuiOverride = _ =>
        {
            tuiCalls++;
            return ExitCodes.Success;
        };

        var nonTtyResult = InvokeConfigCli("config", "--mods-dir", _tempDir, "--projects-dir", _tempDir);
        Assert.That(tuiCalls, Is.EqualTo(0));
        Assert.That(nonTtyResult.Output, Does.Contain("config"));
        Assert.That(nonTtyResult.Output, Does.Contain("models   disabled (opt-in)"));

        // 2. TTY + --json runs JSON RunShow and does NOT launch TUI.
        ConfigCommand.IsInteractiveTty = () => true;
        var jsonResult = InvokeConfigCli("config", "--json", "--game-dir", _tempDir, "--mods-dir", _tempDir, "--projects-dir", _tempDir);
        Assert.That(tuiCalls, Is.EqualTo(0));
        var jsonDoc = JsonDocument.Parse(jsonResult.Output).RootElement;
        Assert.That(jsonDoc.GetProperty("command").GetString(), Is.EqualTo("config"));

        // 3. TTY without --json launches TUI in global mode.
        ConfigTuiState? capturedGlobal = null;
        ConfigCommand.RunTuiOverride = state =>
        {
            tuiCalls++;
            capturedGlobal = state;
            return ExitCodes.Success;
        };
        var tuiGlobalResult = InvokeConfigCli("config");
        Assert.That(tuiGlobalResult.ExitCode, Is.EqualTo(ExitCodes.Success));
        Assert.That(tuiCalls, Is.EqualTo(1));
        Assert.That(capturedGlobal, Is.Not.Null);
        Assert.That(capturedGlobal!.IsModMode, Is.False);

        // 4. TTY with --mod launches TUI in mod mode.
        ConfigTuiState? capturedMod = null;
        ConfigCommand.RunTuiOverride = state =>
        {
            tuiCalls++;
            capturedMod = state;
            return ExitCodes.Success;
        };
        var tuiModResult = InvokeConfigCli("config", "--mod", modDir);
        Assert.That(tuiModResult.ExitCode, Is.EqualTo(ExitCodes.Success));
        Assert.That(tuiCalls, Is.EqualTo(2));
        Assert.That(capturedMod, Is.Not.Null);
        Assert.That(capturedMod!.IsModMode, Is.True);
        Assert.That(capturedMod.ModDir, Is.EqualTo(Path.GetFullPath(modDir)));

        // 5. `subcore config show` NEVER launches TUI even on interactive TTY.
        var showResult = InvokeConfigCli("config", "show", "--mods-dir", _tempDir, "--projects-dir", _tempDir);
        Assert.That(tuiCalls, Is.EqualTo(2));
        Assert.That(showResult.Output, Does.Contain("models   disabled (opt-in)"));
    }

    [Test]
    public async Task Confirming_discard_ignores_shift_s_and_cancels_on_q()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        var syncCalls = 0;
        harness.State.SaveAndSyncHandler = _ =>
        {
            syncCalls++;
            return new TuiSyncOutcome(true, "Synced", []);
        };

        await harness.Automator.WaitUntilTextAsync("Ready");

        harness.State.UpdateGlobal(c => c with { ProjectsDir = "/tmp/dirty-projects" });
        harness.State.Invalidate?.Invoke();
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        await harness.Automator.KeyAsync(Hex1bKey.Q);
        await harness.Automator.WaitUntilTextAsync("Unsaved Changes");

        await harness.Automator.Shift().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Unsaved Changes");
        Assert.That(syncCalls, Is.EqualTo(0));
        Assert.That(File.Exists(harness.State.GlobalConfigPath), Is.False);
        Assert.That(harness.State.ShowSyncModal, Is.False);

        await harness.Automator.KeyAsync(Hex1bKey.Q);
        await harness.Automator.WaitUntilNoTextAsync("Unsaved Changes");
        Assert.That(harness.RunTask.IsCompleted, Is.False);
        Assert.That(harness.State.ConfirmingDiscard, Is.False);
        Assert.That(harness.State.IsDirty, Is.True);
    }

    [Test]
    public async Task Sync_modal_ignores_save_and_resync_keys()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal();

        var syncCalls = 0;
        harness.State.SaveAndSyncHandler = _ =>
        {
            syncCalls++;
            return new TuiSyncOutcome(true, $"Synced #{syncCalls}", ["detail"]);
        };

        await harness.Automator.WaitUntilTextAsync("Ready");

        await harness.Automator.Shift().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Host Sync Summary");
        await harness.Automator.WaitUntilTextAsync("Synced #1");
        Assert.That(syncCalls, Is.EqualTo(1));

        harness.State.UpdateGlobal(c => c with { ProjectsDir = "/tmp/behind-modal" });

        await harness.Automator.Shift().KeyAsync(Hex1bKey.S);
        await harness.Automator.KeyAsync(Hex1bKey.S);
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Host Sync Summary");

        Assert.That(syncCalls, Is.EqualTo(1));
        Assert.That(harness.State.IsDirty, Is.True);
        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.ProjectsDir, Is.Null);
    }

    [Test]
    public async Task Mod_mode_omits_tab_hints_and_uses_agents_sync_modal_title()
    {
        await using var harness = ConfigTuiTestHarness.StartMod();

        harness.State.SaveAndSyncHandler = _ => new TuiSyncOutcome(
            true,
            "Updated AGENTS.md in /tmp/mods/TestMod/AGENTS.md",
            ["Mod AGENTS.md synced successfully"]);

        await harness.Automator.WaitUntilTextAsync("Save & Sync AGENTS.md");
        var screen = harness.GetScreenText();
        Assert.That(screen, Does.Not.Contain("1-4: Tabs"));

        await harness.Automator.Shift().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("AGENTS.md Sync Summary");
        await harness.Automator.WaitUntilTextAsync("Updated AGENTS.md");
    }

    [Test]
    public void Config_show_with_mod_prints_mod_config_in_text_and_json()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-config-show-mod-").FullName;
        SetEnv("XDG_CONFIG_HOME", _tempDir);
        SetEnv("XDG_CACHE_HOME", _tempDir);
        SetEnv("APPDATA", _tempDir);
        SetEnv("LOCALAPPDATA", _tempDir);

        var modDir = Path.Combine(_tempDir, "MyMod");
        Directory.CreateDirectory(modDir);
        new ModConfig
        {
            Folder = "MyCustomModFolder",
            Solution = "MyMod.sln",
            TestProfile = "harmony",
        }.Save(Path.Combine(modDir, ModConfig.FileName));

        var textResult = InvokeConfigCli("config", "show", "--mod", modDir);
        Assert.That(textResult.ExitCode, Is.EqualTo(ExitCodes.Success));
        Assert.That(textResult.Output, Does.Contain("MyCustomModFolder"));
        Assert.That(textResult.Output, Does.Contain("MyMod.sln"));
        Assert.That(textResult.Output, Does.Contain("harmony"));
        Assert.That(textResult.Output, Does.Not.Contain("projects"));

        var jsonResult = InvokeConfigCli("config", "show", "--mod", modDir, "--json");
        Assert.That(jsonResult.ExitCode, Is.EqualTo(ExitCodes.Success));
        var root = JsonDocument.Parse(jsonResult.Output).RootElement;
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("folder").GetString(), Is.EqualTo("MyCustomModFolder"));
        Assert.That(root.GetProperty("solution").GetString(), Is.EqualTo("MyMod.sln"));
        Assert.That(root.GetProperty("test_profile").GetString(), Is.EqualTo("harmony"));
        Assert.That(root.GetProperty("mod").GetProperty("path").GetString(), Is.EqualTo(Path.GetFullPath(modDir)));
    }

    private void SetEnv(string name, string value)
    {
        if (!_savedEnv.ContainsKey(name))
            _savedEnv[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    private static (int ExitCode, string Output) InvokeConfigCli(params string[] args)
    {
        var root = new RootCommand();
        GlobalOptions.AddTo(root);
        root.Subcommands.Add(ConfigCommand.Create());

        using var writer = new StringWriter();
        Console.SetOut(writer);
        var exitCode = root.Parse(args).Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
        return (exitCode, writer.ToString());
    }
}
