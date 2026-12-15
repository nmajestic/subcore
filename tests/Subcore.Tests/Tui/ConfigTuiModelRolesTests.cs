using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;

namespace Subcore.Tests.Tui;

public class ConfigTuiModelRolesTests
{
    [Test]
    public async Task Default_disabled_state_toggles_enabled_via_keyboard_and_saves()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            new SubcoreConfig(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Model Routing Disabled (opt-in)");

        // Focus starts on the TabBar; Tab moves into the first focusable control (the enable Checkbox).
        await harness.Automator.TabAsync();
        await harness.Automator.KeyAsync(Hex1bKey.Spacebar);
        await harness.Automator.WaitUntilTextAsync("Model Routing Enabled");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Models, Is.Not.Null);
        Assert.That(saved.Models!.Enabled, Is.True);
    }

    [Test]
    public async Task Starter_template_picker_annotates_providers_and_applies_user_selected_template()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            new SubcoreConfig(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Starter Template:");

        // Simulate detected Claude host in isolated HostEnvironment.
        File.WriteAllText(Path.Combine(harness.Host.Home, ".claude.json"), "{}");
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("Detected providers: claude");
        await harness.Automator.WaitUntilTextAsync("Claude Only (Pro) [recommended");

        // Tab order: TabBar -> Checkbox -> Roles View btn -> Aliases View btn -> Template Picker -> Apply Template btn.
        await harness.Automator.TabAsync(); // Checkbox
        await harness.Automator.TabAsync(); // Roles View
        await harness.Automator.TabAsync(); // Aliases View
        await harness.Automator.TabAsync(); // Template Picker

        // Open Picker popup and verify Claude + Codex shows [missing: codex].
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Claude + Codex [missing: codex]");

        // Select "Antigravity Only" (index 2: Down twice from index 0) and apply.
        await harness.Automator.DownAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilNoTextAsync("Claude + Codex [missing: codex]");

        await harness.Automator.TabAsync(); // Apply Template button
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Applied template 'Antigravity Only'");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Models, Is.Not.Null);
        Assert.That(saved.Models!.Enabled, Is.True);
        Assert.That(saved.Models.Aliases.ContainsKey("neon"), Is.True);
        Assert.That(saved.Models.Aliases.ContainsKey("hydrogen"), Is.True);
        Assert.That(saved.Models.Roles["architect"].Use, Is.EqualTo("neon"));
        Assert.That(saved.Models.Roles["architect"].ReadOnly, Is.Not.False);
    }

    [Test]
    public async Task Per_role_thinking_level_override_on_shared_alias_preserves_use_and_persists()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep", Effort = "high" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "neon" },
                    ["triager"] = new() { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // Tab from TabBar -> Checkbox -> Roles View -> Aliases View -> Template Picker -> Apply Template -> Roles List
        // -> Custom Role TextBox -> Add Custom Role -> VScrollPanel -> Target btn -> Thinking btn.
        await TabTimesAsync(harness, 11);
        // Cycle Thinking from "(inherit / alias default)" -> none -> low -> medium -> high -> xhigh (5 presses).
        for (var i = 0; i < 5; i++)
            await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("[ xhigh ]");

        // Tab to Apply Role (Fallback btn -> FB Effort? no, Fallback is (none), so next is Apply Role).
        await TabTimesAsync(harness, 2);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Updated role 'architect'");

        // Shift+Tab back to Roles List and move down 7 times to 'triager' (index 7).
        await ShiftTabTimesAsync(harness, 7);
        for (var i = 0; i < 7; i++)
            await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Role Editor: triager");

        // Tab to Thinking btn (Custom Role TextBox -> Add Custom Role -> VScrollPanel -> Boundary -> Target -> Thinking = 6 tabs).
        await TabTimesAsync(harness, 6);
        // Cycle Thinking from "(inherit / alias default)" -> none -> low -> medium (3 presses).
        for (var i = 0; i < 3; i++)
            await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("[ medium ]");

        await TabTimesAsync(harness, 2); // Fallback -> Apply Role
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Updated role 'triager'");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Models!.Roles["architect"].Use, Is.EqualTo("neon"));
        Assert.That(saved.Models.Roles["architect"].Effort, Is.EqualTo("xhigh"));
        Assert.That(saved.Models.Roles["triager"].Use, Is.EqualTo("neon"));
        Assert.That(saved.Models.Roles["triager"].Effort, Is.EqualTo("medium"));
    }

    [Test]
    public async Task Aliases_editor_crud_and_referential_integrity_warning()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep", Effort = "high" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "neon", Effort = "xhigh" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // Switch to Aliases View.
        await TabTimesAsync(harness, 3); // Checkbox -> Roles View -> Aliases View
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon");

        // Tab to New Alias (Template Picker -> Apply Template -> Aliases List -> New Alias = 4 tabs).
        await TabTimesAsync(harness, 4);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: (new)");

        await TabTimesAsync(harness, 2); // VScrollPanel -> Name TextBox
        await harness.Automator.TypeAsync("fast_claude");
        await harness.Automator.TabAsync(); // Target button
        await harness.Automator.TabAsync(); // Provider TextBox
        await harness.Automator.TypeAsync("claude");
        await harness.Automator.TabAsync(); // Model TextBox
        await harness.Automator.TypeAsync("haiku");
        await harness.Automator.TabAsync(); // Tier button -> cycle to 'fast' (1 press)
        await harness.Automator.EnterAsync();
        await harness.Automator.TabAsync(); // Thinking button -> cycle to 'low' (2 presses: (none) -> none -> low)
        await harness.Automator.EnterAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.TabAsync(); // Save Alias button
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Saved alias 'fast_claude'");

        // Edit 'fast_claude' (change thinking level to 'medium') and save.
        await harness.Automator.Shift().KeyAsync(Hex1bKey.Tab); // Back to Thinking button
        await harness.Automator.EnterAsync(); // medium
        await harness.Automator.WaitUntilTextAsync("[ medium ]");
        await harness.Automator.TabAsync(); // Save Alias button
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("think:medium");
        Assert.That(harness.State.DraftConfig.Models!.Aliases["fast_claude"].Effort, Is.EqualTo("medium"));

        // Delete unreferenced 'fast_claude'.
        await harness.Automator.TabAsync(); // Delete Alias button
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Deleted alias 'fast_claude'");

        // Now 'neon' is selected; attempt to delete 'neon' which is referenced by 'architect'.
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Cannot delete 'neon'");
        await harness.Automator.WaitUntilTextAsync("roles: architect");
        Assert.That(harness.State.DraftConfig.Models!.Aliases.ContainsKey("neon"), Is.True);

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Models!.Aliases.ContainsKey("fast_claude"), Is.False);
        Assert.That(saved.Models.Aliases.ContainsKey("neon"), Is.True);
    }

    [Test]
    public async Task Live_provider_and_fallback_diagnostics_display_unavailable_provider_and_active_fallback()
    {
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4",
                        Fallback = new RoleFallbackConfig { Provider = "claude", Model = "sonnet" },
                    },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            config,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        File.WriteAllText(Path.Combine(harness.Host.Home, ".claude.json"), "{}");
        harness.State.Invalidate?.Invoke();

        await harness.Automator.WaitUntilTextAsync("Detected providers: claude");
        await harness.Automator.WaitUntilTextAsync("[warn: provider unavailable -> fallback]");
        await harness.Automator.WaitUntilTextAsync("WARN [models-role:architect]:");
        await harness.Automator.WaitUntilTextAsync("unavailable provider 'codex'");
    }

    [Test]
    public async Task Architect_role_enforces_read_only_boundary_and_cannot_be_flipped_to_read_write()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            new SubcoreConfig(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");
        await harness.Automator.WaitUntilTextAsync("Boundary: [read-only] (enforced — never writes code)");

        var screen = harness.GetScreenText();
        Assert.That(screen, Does.Contain("architect [RO]"));
        Assert.That(screen, Does.Not.Contain("[read-write]"));
    }

    [Test]
    public async Task Adding_custom_role_clears_input_and_moves_list_cursor_to_new_role()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            new SubcoreConfig(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // TabBar -> Checkbox -> Roles View -> Aliases View -> Template Picker -> Apply Template -> Roles List -> Custom TextBox.
        await TabTimesAsync(harness, 7);
        await harness.Automator.TypeAsync("lore_writer");
        await harness.Automator.WaitUntilTextAsync("Custom: lore_writer");

        await harness.Automator.TabAsync(); // Add Custom Role button
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added custom role 'lore_writer'");
        await harness.Automator.WaitUntilTextAsync("Role Editor: lore_writer");

        var screen = harness.GetScreenText();
        var customLine = screen.Split('\n').FirstOrDefault(l => l.Contains("Custom:", StringComparison.Ordinal));
        Assert.That(customLine, Is.Not.Null);
        Assert.That(customLine!, Does.Not.Contain("lore_writer"));

        // Shift+Tab back to Roles List and press Up once: if cursor was on 'lore_writer' (last item),
        // moving Up lands on the last built-in role ('publisher'), not 'architect'.
        await ShiftTabTimesAsync(harness, 2);
        await harness.Automator.UpAsync();
        await harness.Automator.WaitUntilTextAsync("Role Editor: publisher");
    }

    [Test]
    public async Task Clicking_new_alias_clears_name_textbox_on_screen()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            new SubcoreConfig(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // Switch to Aliases View (starts in New Alias mode because no aliases exist).
        await TabTimesAsync(harness, 3);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: (new)");

        // Template Picker -> Apply Template -> Aliases List -> New Alias -> VScrollPanel -> Name TextBox.
        await TabTimesAsync(harness, 6);
        await harness.Automator.TypeAsync("temp_alias");
        await harness.Automator.WaitUntilTextAsync("temp_alias");

        // Shift+Tab back to New Alias button and click it.
        await ShiftTabTimesAsync(harness, 2);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilNoTextAsync("temp_alias");

        var screen = harness.GetScreenText();
        var nameLine = screen.Split('\n').FirstOrDefault(l => l.Contains("Name:", StringComparison.Ordinal));
        Assert.That(nameLine, Is.Not.Null);
        Assert.That(nameLine!, Does.Not.Contain("temp_alias"));
    }

    [Test]
    public async Task Renaming_existing_alias_updates_references_atomically_and_rejects_duplicate()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep", Effort = "high" },
                    ["other"] = new() { Provider = "claude", Model = "sonnet" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "neon", Effort = "xhigh" },
                    ["implementer"] = new()
                    {
                        Provider = "claude",
                        Model = "sonnet",
                        Fallback = new RoleFallbackConfig { Use = "neon" },
                    },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // Switch to Aliases View ('neon' is index 0 before 'other').
        await TabTimesAsync(harness, 3);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon");

        // Tab to Name TextBox (Template Picker -> Apply Template -> Aliases List -> New Alias -> VScrollPanel -> Name TextBox).
        await TabTimesAsync(harness, 6);
        for (var i = 0; i < 4; i++)
            await harness.Automator.KeyAsync(Hex1bKey.Backspace);
        await harness.Automator.TypeAsync("other");

        // Tab to Save Alias (Target -> Provider -> Model -> Tier -> Thinking -> Save Alias).
        await TabTimesAsync(harness, 6);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias 'other' already exists.");
        Assert.That(harness.State.DraftConfig.Models!.Aliases.ContainsKey("neon"), Is.True);
        Assert.That(harness.State.DraftConfig.Models.Aliases["other"].Provider, Is.EqualTo("claude"));

        // Shift+Tab back to Name TextBox and rename 'neon' -> 'neon_v2'.
        await ShiftTabTimesAsync(harness, 6);
        for (var i = 0; i < 5; i++)
            await harness.Automator.KeyAsync(Hex1bKey.Backspace);
        await harness.Automator.TypeAsync("neon_v2");

        await TabTimesAsync(harness, 6);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Renamed alias 'neon' -> 'neon_v2'");
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon_v2");

        var models = harness.State.DraftConfig.Models!;
        Assert.That(models.Aliases.Count, Is.EqualTo(2));
        Assert.That(models.Aliases.ContainsKey("neon"), Is.False);
        Assert.That(models.Aliases.ContainsKey("neon_v2"), Is.True);
        Assert.That(models.Roles["architect"].Use, Is.EqualTo("neon_v2"));
        Assert.That(models.Roles["implementer"].Fallback!.Use, Is.EqualTo("neon_v2"));

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Models!.Aliases.ContainsKey("neon"), Is.False);
        Assert.That(saved.Models.Aliases.ContainsKey("neon_v2"), Is.True);
        Assert.That(saved.Models.Roles["architect"].Use, Is.EqualTo("neon_v2"));
        Assert.That(saved.Models.Roles["implementer"].Fallback!.Use, Is.EqualTo("neon_v2"));
    }

    [Test]
    public async Task Creating_alias_zzz_when_aaa_exists_highlights_zzz_and_deletes_zzz()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["aaa"] = new() { Provider = "claude", Model = "sonnet" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // Switch to Aliases View.
        await TabTimesAsync(harness, 3);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: aaa");

        // New Alias -> Name -> Provider -> Model -> Save Alias.
        await TabTimesAsync(harness, 4);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: (new)");

        await TabTimesAsync(harness, 2); // VScrollPanel -> Name
        await harness.Automator.TypeAsync("zzz");
        await harness.Automator.TabAsync(); // Target
        await harness.Automator.TabAsync(); // Provider
        await harness.Automator.TypeAsync("codex");
        await harness.Automator.TabAsync(); // Model
        await harness.Automator.TypeAsync("gpt-5.4");
        await TabTimesAsync(harness, 3); // Tier -> Thinking -> Save Alias
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Saved alias 'zzz'");
        await harness.Automator.WaitUntilTextAsync("Alias Editor: zzz");

        // Delete Alias should target the newly highlighted 'zzz', leaving 'aaa' intact.
        await harness.Automator.TabAsync(); // Delete Alias
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Deleted alias 'zzz'");
        await harness.Automator.WaitUntilTextAsync("Alias Editor: aaa");

        Assert.That(harness.State.DraftConfig.Models!.Aliases.ContainsKey("zzz"), Is.False);
        Assert.That(harness.State.DraftConfig.Models.Aliases.ContainsKey("aaa"), Is.True);
    }

    [Test]
    public async Task Renaming_alias_reloads_role_editor_when_switching_back_to_roles_view()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep", Effort = "high" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");
        await harness.Automator.WaitUntilTextAsync("[ neon ]");

        // Switch to Aliases View.
        await TabTimesAsync(harness, 3);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon");

        // Tab to Name TextBox and rename 'neon' -> 'neon_v2'.
        await TabTimesAsync(harness, 6);
        for (var i = 0; i < 4; i++)
            await harness.Automator.KeyAsync(Hex1bKey.Backspace);
        await harness.Automator.TypeAsync("neon_v2");

        // Tab to Save Alias (Target -> Provider -> Model -> Tier -> Thinking -> Save Alias).
        await TabTimesAsync(harness, 6);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Renamed alias 'neon' -> 'neon_v2'");

        // Switch back to Roles View via Shift+Tab back to Roles View button.
        await ShiftTabTimesAsync(harness, 13);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");
        await harness.Automator.WaitUntilTextAsync("[ neon_v2 ]");
        await harness.Automator.WaitUntilNoTextAsync("[ neon ]");

        // Tab to Apply Role and click it; should succeed cleanly with neon_v2.
        // Roles View -> Aliases View -> Template Picker -> Apply Template -> Roles List -> Custom Role -> Add Custom Role
        // -> VScrollPanel -> Target -> Thinking -> Fallback -> Apply Role (11 tabs; FB Think is hidden when Fallback is (none)).
        await TabTimesAsync(harness, 11);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Updated role 'architect'");
        Assert.That(harness.State.DraftConfig.Models!.Roles["architect"].Use, Is.EqualTo("neon_v2"));
    }

    [Test]
    public async Task Creating_new_alias_with_existing_name_rejects_and_preserves_original()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");

        // Switch to Aliases View.
        await TabTimesAsync(harness, 3);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon");

        // Click New Alias.
        await TabTimesAsync(harness, 4);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: (new)");

        // Enter existing alias name 'neon' and provider/model, then click Save Alias.
        await TabTimesAsync(harness, 2); // VScrollPanel -> Name
        await harness.Automator.TypeAsync("neon");
        await harness.Automator.TabAsync(); // Target
        await harness.Automator.TabAsync(); // Provider
        await harness.Automator.TypeAsync("codex");
        await harness.Automator.TabAsync(); // Model
        await harness.Automator.TypeAsync("gpt-5.4");
        await TabTimesAsync(harness, 3); // Tier -> Thinking -> Save Alias
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Alias 'neon' already exists.");
        Assert.That(harness.State.DraftConfig.Models!.Aliases["neon"].Provider, Is.EqualTo("antigravity"));
        Assert.That(harness.State.DraftConfig.Models.Aliases["neon"].Model, Is.EqualTo("gemini-4-neon"));
    }

    [Test]
    public async Task Model_roles_tab_renders_cleanly_at_80x24()
    {
        var initial = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Tier = "deep" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            initial,
            width: 80,
            height: 24,
            tabs: [new ModelRolesTab()]);

        await harness.Automator.WaitUntilTextAsync("Role Editor: architect");
        await harness.Automator.WaitUntilTextAsync("Roles");

        // Switch to Aliases View at 80x24 and verify it renders cleanly too.
        await TabTimesAsync(harness, 3);
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Alias Editor: neon");
    }

    private static async Task TabTimesAsync(ConfigTuiTestHarness harness, int count)
    {
        for (var i = 0; i < count; i++)
            await harness.Automator.TabAsync();
    }

    private static async Task ShiftTabTimesAsync(ConfigTuiTestHarness harness, int count)
    {
        for (var i = 0; i < count; i++)
            await harness.Automator.Shift().KeyAsync(Hex1bKey.Tab);
    }
}
