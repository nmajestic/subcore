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

        // Focus: [Mod Settings] -> [Model Overrides] -> folder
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

        // Move focus: models.enabled picker -> VScrollPanel -> architect -> implementer, then select implementer
        await harness.Automator.TabAsync(); // models.enabled
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // architect
        await harness.Automator.TabAsync(); // implementer
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");
        await harness.Automator.WaitUntilTextAsync("Inherited global: neon | thinking: high | fallback: (none)");

        // Tab past remaining 9 role buttons to reach Target Picker:
        // designer, artist, navigator, researcher, reviewer, triager, runner, migrator, publisher (9 tabs) + 1 = 10 tabs
        for (var i = 0; i < 10; i++)
            await harness.Automator.TabAsync();

        // Target Picker: ["(inherit from global)", "(inline)", "hydrogen", "neon"] -> select "neon" (index 3)
        await PickAsync(harness.Automator, "(inline)", steps: 3, down: true);

        // Thinking (effort) Picker: ["(alias default)", "none", "low", "medium", "high", "xhigh", "max", "ultrathink"] -> select "xhigh" (index 5)
        await harness.Automator.TabAsync();
        await PickAsync(harness.Automator, "ultrathink", steps: 5, down: true);

        // Fallback Picker: ["(none)", "(inline)", "hydrogen", "neon"] -> select "hydrogen" (index 2)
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

        // Focus models.enabled Picker (currently "Force Disabled" at index 2) -> reset to index 0 ("Inherit global...")
        await harness.Automator.TabAsync();
        await PickAsync(harness.Automator, "Force Enabled", steps: 2, down: false);
        await harness.Automator.WaitUntilTextAsync("Updated mod models.enabled");

        // Select implementer role (VScrollPanel -> architect -> implementer)
        await harness.Automator.TabAsync(); // VScrollPanel
        await harness.Automator.TabAsync(); // architect
        await harness.Automator.TabAsync(); // implementer
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Selected Role Mod Override: implementer");

        // Tab to [Clear Mod Override]:
        // 9 remaining roles + Target + Thinking + Fallback + FB Thinking + Read-only + Apply + Clear = 16 tabs
        for (var i = 0; i < 16; i++)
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

        // Tab to folder TextBox and enter invalid folder name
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
