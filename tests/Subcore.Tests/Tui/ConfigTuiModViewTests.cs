using Hex1b.Automation;
using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Tests.Tui;

public class ConfigTuiModViewTests
{
    [Test]
    public async Task Mod_settings_edit_and_save_persists_all_fields()
    {
        var globalConfig = new SubcoreConfig
        {
            Profiles = new Dictionary<string, ProfileConfig>(StringComparer.Ordinal)
            {
                ["harmony-dev"] = new ProfileConfig(),
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Focus: [Mod Settings] -> [Model Overrides] -> VScrollPanel -> folder
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("CustomModFolder");

        // -> solution
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("Source/CustomMod.slnx");

        // -> docs_slug
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("custom-mod");

        // -> test_profile Picker: ["(none / default)", "default", "harmony-dev"]
        await harness.Automator.TabAsync();
        await PickAsync(harness.Automator, "harmony-dev", steps: 2, down: true);
        await harness.Automator.WaitUntilTextAsync("harmony-dev ▼");

        // -> Add pattern TextBox -> Add Extra File button
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("LICENSE.md");
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("- LICENSE.md");

        // Save via Ctrl+S
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");

        var saved = ModConfig.Load(harness.State.ModConfigPath!);
        Assert.That(saved.Folder, Is.EqualTo("CustomModFolder"));
        Assert.That(saved.Solution, Is.EqualTo("Source/CustomMod.slnx"));
        Assert.That(saved.DocsSlug, Is.EqualTo("custom-mod"));
        Assert.That(saved.TestProfile, Is.EqualTo("harmony-dev"));
        Assert.That(saved.ExtraFiles, Is.EqualTo(new[] { "LICENSE.md" }));
    }

    [Test]
    public async Task Per_mod_model_overrides_display_inherited_global_values_and_persist_effort_and_fallback()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5", Effort = "high" },
                    ["hydrogen"] = new ModelTargetConfig { Provider = "openai", Model = "gpt-5.4", Effort = "medium" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides section
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");
        await harness.Automator.WaitUntilTextAsync("implementer");
        await harness.Automator.WaitUntilTextAsync("[inherited: global]");

        // Verify architect is strictly locked read-only by default
        await harness.Automator.WaitUntilTextAsync("Locked ON (architect is strictly read-only)");

        // Roles List is focused upon entering Model Overrides -> select implementer with Down arrow
        await harness.Automator.DownAsync(); // implementer

        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");
        await harness.Automator.WaitUntilTextAsync("Inherited global: neon | thinking: high | fallback: (none)");

        // Tab to Target Picker (VScrollPanel -> Target)
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // Target Picker

        // Target Picker: ["(inherit from global)", "(inline)", "hydrogen", "neon"] -> select "neon" (index 3)
        await PickAsync(harness.Automator, "(inline)", steps: 3, down: true);

        // Thinking (effort) Picker: ["(alias default)", "none", "low", "medium", "high", "xhigh", "max", "ultrathink"] -> select "xhigh" (index 5)
        await harness.Automator.TabAsync();
        await PickAsync(harness.Automator, "ultrathink", steps: 5, down: true);

        // Fallback Picker: ["(inherit from global)", "(none)", "(inline)", "hydrogen", "neon"] -> from "(none)" (index 1) to "hydrogen" (index 3)
        await harness.Automator.TabAsync();
        await PickAsync(harness.Automator, "hydrogen", steps: 2, down: true);

        // Tab past FB Thinking Picker and Read-only Picker to [Apply Mod Override]
        await harness.Automator.TabAsync(); // FB Thinking
        await harness.Automator.TabAsync(); // Read-only
        await harness.Automator.TabAsync(); // Apply Mod Override
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Applied mod override for 'implementer'");
        await harness.Automator.WaitUntilTextAsync("[mod override]");

        // Save via Ctrl+S
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");

        var saved = ModConfig.Load(harness.State.ModConfigPath!);
        Assert.That(saved.Models, Is.Not.Null);
        Assert.That(saved.Models!.Roles.ContainsKey("implementer"), Is.True);
        var impl = saved.Models.Roles["implementer"];
        Assert.That(impl.Use, Is.EqualTo("neon"));
        Assert.That(impl.Effort, Is.EqualTo("xhigh"));
        Assert.That(impl.Fallback?.Use, Is.EqualTo("hydrogen"));
    }

    [Test]
    public async Task Clearing_mod_override_and_enabled_override_cleans_models_to_null()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5" },
                },
            },
        };

        var initialMod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Enabled = false,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig { Use = "neon", Effort = "xhigh" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: initialMod,
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");

        // Roles List is focused -> Shift+Tab to models.enabled Picker (currently "Force Disabled" at index 2) -> reset to index 0
        await harness.Automator.Shift().TabAsync();
        await PickAsync(harness.Automator, "Force Enabled", steps: 2, down: false);
        await harness.Automator.WaitUntilTextAsync("Updated mod models.enabled");

        // Tab back to Roles List and select implementer role
        await harness.Automator.TabAsync(); // Roles List
        await harness.Automator.DownAsync(); // implementer
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");

        // Tab to [Clear Mod Override]:
        // VScrollPanel + Target + Thinking + Fallback + FB Thinking + Read-only + Apply + Clear = 8 tabs
        for (var i = 0; i < 8; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Cleared mod override for 'implementer'");
        Assert.That(harness.State.DraftModConfig?.Models, Is.Null);

        // Save via Ctrl+S
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");

        var saved = ModConfig.Load(harness.State.ModConfigPath!);
        Assert.That(saved.Models, Is.Null);
    }

    [Test]
    public async Task Validation_prevents_saving_invalid_mod_folder_name_until_fixed()
    {
        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: new SubcoreConfig(),
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Tab to folder TextBox ([Model Overrides] -> VScrollPanel -> folder) and enter invalid folder name
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync(".bad/folder");

        await harness.Automator.WaitUntilTextAsync("! Mod folder '.bad/folder' cannot start with '.'.");
        await harness.Automator.WaitUntilTextAsync("ERROR:");

        // Attempt save via Ctrl+S -> blocked, file not created
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("ERROR:");
        Assert.That(File.Exists(harness.State.ModConfigPath!), Is.False);

        // Clear and enter a valid folder name
        for (var i = 0; i < ".bad/folder".Length; i++)
            await harness.Automator.BackspaceAsync();
        await harness.Automator.TypeAsync("GoodFolder");

        await harness.Automator.WaitUntilNoTextAsync("ERROR:");
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");

        var saved = ModConfig.Load(harness.State.ModConfigPath!);
        Assert.That(saved.Folder, Is.EqualTo("GoodFolder"));
    }

    [Test]
    public async Task Overriding_only_thinking_level_preserves_inherited_global_fallback_and_refreshes_editor()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5", Effort = "high" },
                    ["hydrogen"] = new ModelTargetConfig { Provider = "openai", Model = "gpt-5.4", Effort = "medium" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig
                    {
                        Use = "neon",
                        Fallback = new RoleFallbackConfig { Use = "hydrogen" },
                    },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides and select implementer
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");

        await harness.Automator.DownAsync(); // implementer
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");
        await harness.Automator.WaitUntilTextAsync("Inherited global: neon | thinking: high | fallback: hydrogen");

        // Tab to Thinking (effort) Picker: VScrollPanel -> Target -> Thinking
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // Target
        await harness.Automator.TabAsync(); // Thinking
        await PickAsync(harness.Automator, "ultrathink", steps: 5, down: true); // xhigh

        // Tab to [Apply Mod Override]: Fallback -> FB Thinking -> Read-only -> Apply
        await harness.Automator.TabAsync(); // Fallback
        await harness.Automator.TabAsync(); // FB Thinking
        await harness.Automator.TabAsync(); // Read-only
        await harness.Automator.TabAsync(); // Apply Mod Override
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Applied mod override for 'implementer'");
        // Editor UI should immediately refresh to show persisted values instead of "(inherit from global)"
        await harness.Automator.WaitUntilTextAsync("neon ▼");
        await harness.Automator.WaitUntilTextAsync("xhigh ▼");
        await harness.Automator.WaitUntilTextAsync("hydrogen ▼");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");

        var saved = ModConfig.Load(harness.State.ModConfigPath!);
        Assert.That(saved.Models, Is.Not.Null);
        var impl = saved.Models!.Roles["implementer"];
        Assert.That(impl.Use, Is.EqualTo("neon"));
        Assert.That(impl.Effort, Is.EqualTo("xhigh"));
        Assert.That(impl.Fallback?.Use, Is.EqualTo("hydrogen"));
    }

    [Test]
    public async Task Model_overrides_renders_cleanly_at_80x24()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 80,
            height: 24,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: architect");

        // Roles List is focused upon entering Model Overrides; DownArrow selects implementer
        await harness.Automator.DownAsync(); // implementer
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");

        for (var i = 0; i < 7; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.WaitUntilTextAsync("Apply Mod Override");
    }

    [Test]
    public async Task Extra_files_on_submit_adds_pattern_and_duplicate_shows_inline_status_feedback()
    {
        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: new SubcoreConfig(),
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Focus: [Mod Settings] -> [Model Overrides] -> VScrollPanel -> folder -> solution -> docs_slug -> test_profile -> Add pattern
        for (var i = 0; i < 7; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.TypeAsync("LICENSE.md");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("- LICENSE.md");
        await harness.Automator.WaitUntilTextAsync("Added 'LICENSE.md' to extra_files");

        // Adding the first extra_file inserts the extra_files List and Remove Selected button above Add pattern,
        // so Tab twice to return focus to Add pattern before submitting a duplicate entry.
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("LICENSE.md");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("'LICENSE.md' is already in extra_files.");
        Assert.That(harness.State.DraftModConfig?.ExtraFiles, Is.EqualTo(new[] { "LICENSE.md" }));
    }

    [Test]
    public async Task Toggling_target_to_inline_keeps_fallback_picker_at_none()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides and select implementer (global has no fallback -> Fallback: (none))
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");
        await harness.Automator.DownAsync(); // implementer
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");
        await harness.Automator.WaitUntilTextAsync("(none) ▼");

        // Tab to Target Picker and select "(inline)" (index 1)
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // Target Picker
        await PickAsync(harness.Automator, "(inline)", steps: 1, down: true);

        // Inline target fields appear, and Fallback must remain "(none) ▼" (not corrupted to "(inherit from global) ▼")
        await harness.Automator.WaitUntilTextAsync("(inline) ▼");
        await harness.Automator.WaitUntilTextAsync("Provider:");
        await harness.Automator.WaitUntilTextAsync("(none) ▼");
        await harness.Automator.WaitUntilNoTextAsync("(inherit from global) ▼");
    }

    [Test]
    public async Task Overriding_only_fallback_preserves_inherited_global_effort_and_read_only()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5" },
                    ["hydrogen"] = new ModelTargetConfig { Provider = "openai", Model = "gpt-5.4" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig
                    {
                        Use = "neon",
                        Effort = "high",
                        ReadOnly = true,
                    },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides and select implementer
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");
        await harness.Automator.DownAsync(); // implementer
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");
        await harness.Automator.WaitUntilTextAsync("Inherited global: neon | thinking: high | fallback: (none)");

        // Tab to Fallback Picker: VScrollPanel -> Target -> Thinking -> Fallback
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // Target
        await harness.Automator.TabAsync(); // Thinking
        await harness.Automator.TabAsync(); // Fallback

        // Fallback Picker: ["(inherit from global)", "(none)", "(inline)", "hydrogen", "neon"] -> from "(none)" (1) to "hydrogen" (3)
        await PickAsync(harness.Automator, "hydrogen", steps: 2, down: true);

        // Tab past FB Thinking and Read-only to [Apply Mod Override]
        await harness.Automator.TabAsync(); // FB Thinking
        await harness.Automator.TabAsync(); // Read-only
        await harness.Automator.TabAsync(); // Apply Mod Override
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Applied mod override for 'implementer'");
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");

        var saved = ModConfig.Load(harness.State.ModConfigPath!);
        Assert.That(saved.Models, Is.Not.Null);
        var impl = saved.Models!.Roles["implementer"];
        Assert.That(impl.Use, Is.EqualTo("neon"));
        Assert.That(impl.Fallback?.Use, Is.EqualTo("hydrogen"));
        Assert.That(impl.Effort, Is.EqualTo("high"));
        Assert.That(impl.ReadOnly, Is.True);
    }

    [Test]
    public async Task Clearing_mod_only_custom_role_updates_roles_cursor_and_editor_header_to_publisher()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5" },
                },
            },
        };

        var initialMod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["lore_writer"] = new RoleBindingConfig { Use = "neon" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: initialMod,
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (12)");

        // Move down 11 times from architect (0) to lore_writer (11)
        for (var i = 0; i < 11; i++)
            await harness.Automator.DownAsync();

        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: lore_writer");

        // Tab to [Clear Mod Override]:
        // VScrollPanel + Target + Thinking + Fallback + FB Thinking + Read-only + Apply + Clear = 8 tabs
        for (var i = 0; i < 8; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Cleared mod override for 'lore_writer'");
        await harness.Automator.WaitUntilTextAsync("Roles (11)");
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: publisher");
        await harness.Automator.WaitUntilTextAsync("> publisher");
        await harness.Automator.WaitUntilNoTextAsync("Selected Role Mod Override: lore_writer");
    }

    [Test]
    public async Task Toggling_target_between_inherit_and_alias_keeps_thinking_picker_synced()
    {
        var globalConfig = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["neon"] = new ModelTargetConfig { Provider = "anthropic", Model = "claude-sonnet-4-5" },
                    ["hydrogen"] = new ModelTargetConfig { Provider = "openai", Model = "gpt-5.4" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new RoleBindingConfig { Use = "neon", Effort = "high" },
                },
            },
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");

        // Switch to Model Overrides and select implementer
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Roles (11)");
        await harness.Automator.DownAsync(); // implementer
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");
        await harness.Automator.WaitUntilTextAsync("(inherit from global) ▼");

        // Case B: Pick Thinking = "medium" (index 4: ["(inherit from global)", "(alias default)", "none", "low", "medium", ...])
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // Target Picker
        await harness.Automator.TabAsync(); // Thinking Picker
        await PickAsync(harness.Automator, "ultrathink", steps: 4, down: true); // medium
        await harness.Automator.WaitUntilTextAsync("medium ▼");

        // Switch Target from "(inherit from global)" (index 0) to "hydrogen" (index 2: ["(inherit from global)", "(inline)", "hydrogen", "neon"])
        await harness.Automator.Shift().TabAsync(); // Target Picker
        await PickAsync(harness.Automator, "(inline)", steps: 2, down: true); // hydrogen
        await harness.Automator.WaitUntilTextAsync("hydrogen ▼");
        // Thinking picker must still show "medium ▼" (NOT shifted to "high ▼")!
        await harness.Automator.WaitUntilTextAsync("medium ▼");
        Assert.That(harness.GetScreenText(), Does.Not.Contain("high ▼"));

        // Case A: Switch Thinking to "(alias default)" (index 0 in 8-item list), then switch Target back to "(inherit from global)"
        // After _editorRevision++ recreated the editor subtree, move focus to Target Picker, then Thinking Picker
        await harness.Automator.TabAsync(); // VScrollPanel or next focusable; locate via Shift+Tab / Tab cleanly
        // Re-verify Case A with a fresh clean harness for deterministic focus indexing
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.Q);
        await harness.WaitForExitAsync();

        await using var harnessA = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: globalConfig,
            width: 120,
            height: 38,
            modView: new ModConfigTuiView());

        await harnessA.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");
        await harnessA.Automator.TabAsync();
        await harnessA.Automator.EnterAsync();
        await harnessA.Automator.WaitUntilTextAsync("Roles (11)");
        await harnessA.Automator.DownAsync(); // implementer
        await harnessA.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");

        // Target: "(inherit from global)" -> "hydrogen" (clears EffortInheritGlobal to "") -> back to "(inherit from global)"
        await harnessA.Automator.TabAsync(); // VScrollPanel
        await harnessA.Automator.TabAsync(); // Target Picker
        await PickAsync(harnessA.Automator, "(inline)", steps: 2, down: true); // hydrogen
        await harnessA.Automator.WaitUntilTextAsync("hydrogen ▼");
        await harnessA.Automator.WaitUntilTextAsync("(alias default) ▼");

        // Focus shifted on _editorRevision++; focus Target Picker (which currently displays "hydrogen ▼")
        // Verify pressing Shift+Tab/Tab back to Target Picker and selecting "(inherit from global)" keeps Thinking at "(alias default) ▼"
        var maxTabs = 15;
        for (var i = 0; i < maxTabs; i++)
        {
            await harnessA.Automator.TabAsync();
            await harnessA.Automator.EnterAsync();
            await harnessA.Automator.WaitAsync(80);
            var screen = harnessA.GetScreenText();
            if (screen.Contains("(inline)") && screen.Contains("neon"))
            {
                await harnessA.Automator.UpAsync();
                await harnessA.Automator.UpAsync();
                await harnessA.Automator.EnterAsync();
                await harnessA.Automator.WaitAsync(100);
                break;
            }

            await harnessA.Automator.EscapeAsync();
            await harnessA.Automator.WaitAsync(50);
        }

        await harnessA.Automator.WaitUntilTextAsync("(inherit from global) ▼");
        // Thinking picker MUST display "(alias default) ▼" matching _editEffort == "", NOT "(inherit from global) ▼"!
        await harnessA.Automator.WaitUntilTextAsync("(alias default) ▼");
    }

    [Test]
    public async Task Mod_settings_renders_cleanly_at_80x24_with_many_extra_files()
    {
        var modConfig = new ModConfig
        {
            ExtraFiles = ["LICENSE.md", "README.md", "CHANGELOG.md", "Textures/Icon.png", "Sounds/Click.wav"],
        };

        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: modConfig,
            globalConfig: new SubcoreConfig(),
            width: 80,
            height: 24,
            modView: new ModConfigTuiView());

        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");
        await harness.Automator.WaitUntilTextAsync("extra_files (5):");
        Assert.That(harness.RunTask.IsFaulted, Is.False);
    }

    private static async Task PickAsync(
        Hex1bTerminalAutomator automator,
        string popupMarker,
        int steps,
        bool down)
    {
        await automator.EnterAsync();
        await automator.WaitUntilTextAsync(popupMarker);
        for (var i = 0; i < steps; i++)
        {
            if (down)
                await automator.DownAsync();
            else
                await automator.UpAsync();
        }

        await automator.EnterAsync();
        await automator.WaitAsync(100);
    }
}
