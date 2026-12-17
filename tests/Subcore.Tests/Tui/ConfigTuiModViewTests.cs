using System.Text.RegularExpressions;
using Hex1b.Automation;
using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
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

    [Test]
    public async Task Mod_starts_on_the_global_model_settings_and_stores_only_what_it_changes()
    {
        await using var harness = await StartOnModelsAsync();
        await harness.Automator.WaitUntilTextAsync("This mod follows the global settings for every role.");
        Assert.That(harness.LineWith("implementer"), Does.Contain("big").And.Contain("global"));

        await harness.ClickAsync("implementer");
        await harness.Automator.WaitUntilTextAsync("Role: implementer");
        await harness.ChooseAsync("Thinking", "xhigh");
        await harness.Automator.WaitUntilTextAsync("Set by this mod: implementer.");

        var saved = await SaveModAsync(harness);
        Assert.That(saved.Models!.Roles, Has.Count.EqualTo(1));
        Assert.That(
            saved.Models.Roles["implementer"],
            Is.EqualTo(GlobalModels.Roles["implementer"] with { Effort = "xhigh" }),
            "Changing one field keeps the rest of the global role.");

        await harness.ClickAsync("Use global settings");
        await harness.Automator.WaitUntilTextAsync("This mod follows the global settings for every role.");
        Assert.That((await SaveModAsync(harness)).Models, Is.Null);
    }

    [Test]
    public async Task Picking_the_global_value_again_removes_the_mod_setting()
    {
        await using var harness = await StartOnModelsAsync();
        await harness.ClickAsync("implementer");
        await harness.Automator.WaitUntilTextAsync("Role: implementer");

        await harness.ChooseAsync("Model", "small");
        await harness.Automator.WaitUntilTextAsync("Set by this mod: implementer.");
        await harness.ChooseAsync("Model", "big");
        await harness.Automator.WaitUntilTextAsync("Set by this mod: implementer.");
        await harness.ChooseAsync("If unavailable", "small");

        await harness.Automator.WaitUntilTextAsync("This mod follows the global settings for every role.");
        Assert.That(harness.State.DraftModConfig!.Models, Is.Null);
    }

    [Test]
    public async Task Mod_can_turn_routing_and_parallel_work_off_or_follow_global()
    {
        await using var harness = await StartOnModelsAsync();
        await harness.Automator.WaitUntilTextAsync("Same as global (on) ▼");
        await harness.Automator.WaitUntilTextAsync("Same as global (up to 3 at once) ▼");

        await harness.ChooseAsync("Model routing:", "Off");
        await harness.Automator.WaitUntilTextAsync("Routing is off for this mod");
        await harness.ChooseAsync("Parallel work:", "Up to 8 at once");
        await harness.Automator.WaitUntilTextAsync("Up to 8 at once ▼");

        var saved = (await SaveModAsync(harness)).Models!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.Enabled, Is.False);
            Assert.That(saved.Parallel, Is.EqualTo(new ParallelConfig { Enabled = true, MaxAgents = 8 }));
        }

        await harness.ChooseAsync("Model routing:", "Same as global");
        await harness.ChooseAsync("Parallel work:", "Same as global");
        await harness.Automator.WaitUntilTextAsync("Same as global (up to 3 at once) ▼");
        Assert.That((await SaveModAsync(harness)).Models, Is.Null);
    }

    [Test]
    public async Task Mod_that_uses_a_deleted_global_alias_says_so()
    {
        await using var harness = await StartOnModelsAsync(new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal) { ["reviewer"] = new() { Use = "gone" } },
            },
        });

        await harness.Automator.WaitUntilTextAsync("'gone'");
    }

    [Test]
    public async Task Model_overrides_fit_at_80x24()
    {
        await using var harness = await StartOnModelsAsync(width: 80, height: 24);
        await harness.Automator.WaitUntilTextAsync("Role: architect");

        foreach (var text in new[] { "Set by", "publisher", "File access", "Follows the global settings.", "only." })
            Assert.That(harness.GetScreenText(), Does.Contain(text));
    }

    [Test]
    public async Task Mod_model_overrides_do_not_reinspect_providers_on_redraw()
    {
        var inspectCount = 0;
        await using var harness = ConfigTuiTestHarness.StartMod(
            modConfig: new ModConfig(),
            globalConfig: new SubcoreConfig { Models = GlobalModels },
            width: 120,
            height: 38,
            modView: new ModConfigTuiView(),
            providerInspector: (host, config, system) =>
            {
                Interlocked.Increment(ref inspectCount);
                return ModelRoutingDiagnostics.InspectProviders(host, config, system);
            });

        await harness.ClickAsync("Model Overrides");
        await harness.Automator.WaitUntilTextAsync("● Model Overrides");
        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(1));

        await harness.ChooseAsync("Thinking", "xhigh");
        await harness.Automator.WaitUntilTextAsync("xhigh ▼");
        await harness.ChooseAsync("Model routing:", "Off");
        await harness.Automator.WaitUntilTextAsync("Routing is off for this mod");

        await harness.ClickAsync("Mod Settings");
        await harness.Automator.WaitUntilTextAsync("Mod Settings (subcore.json)");
        await harness.ClickAsync("Model Overrides");
        await harness.Automator.WaitUntilTextAsync("● Model Overrides");
        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(1));

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved subcore.json");
        Assert.That(() => Volatile.Read(ref inspectCount), Is.EqualTo(2).After(5000, 10));
    }

    [Test]
    public async Task Mod_model_overrides_shows_no_file_problem_when_catalog_files_are_valid()
    {
        await using var harness = await StartOnModelsAsync(width: 80, height: 24);
        await harness.Automator.WaitUntilTextAsync("Role: architect");
        var normalized = CollapseWhitespace(harness.GetScreenText());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(normalized, Does.Contain("This mod follows the global settings for every role."));
            Assert.That(normalized, Does.Not.Contain("Skipped "));
        }
    }

    [Test]
    public async Task Mod_model_overrides_shows_single_catalog_problem_and_keeps_routing_off_status_at_80x24()
    {
        await using var harness = await StartOnModelsAsync(
            new ModConfig { Models = new ModModelsConfig { Enabled = false } },
            width: 80,
            height: 24,
            prepareHost: host => WriteFile(
                Path.Combine(host.Home, ".codex", "models_cache.json"),
                "{\n  \"ok\": true,\n  broken\n}"));

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        var screen = harness.GetScreenText();
        var normalized = CollapseWhitespace(screen);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(normalized, Does.Contain("models_cache.json: not valid JSON (line 3)."));
            Assert.That(normalized, Does.Not.Contain("more)"));
            Assert.That(normalized, Does.Contain("Routing is off for this mod, so these choices wait until you turn it on."));
            foreach (var text in new[] { "Model routing:", "Parallel work:", "File access", "Tab: Focus" })
                Assert.That(screen, Does.Contain(text));
        }
    }

    [Test]
    public async Task Mod_model_overrides_shows_multiple_catalog_problems_with_long_path_at_80x24()
    {
        const string longCodexDir = "very/deeply/nested/workspace/directory/for/long/path/testing/.codex";
        await using var harness = await StartOnModelsAsync(
            width: 80,
            height: 24,
            extraEnvVars: new Dictionary<string, string>(StringComparer.Ordinal) { ["CODEX_HOME"] = longCodexDir },
            prepareHost: host =>
            {
                WriteFile(
                    Path.Combine(host.Home, longCodexDir, "models_cache.json"),
                    "{\n  \"ok\": true,\n  broken\n}");
                WriteFile(
                    Path.Combine(host.Home, ".t3", "userdata", "model-manifest.json"),
                    "{ not json");
            });

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        var screen = harness.GetScreenText();
        var normalized = CollapseWhitespace(screen);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(normalized, Does.Contain("models_cache.json: not valid JSON (line 3). (+1 more)"));
            Assert.That(normalized, Does.Contain("This mod follows the global settings for every role."));
            foreach (var text in new[] { "Model routing:", "Parallel work:", "File access", "Tab: Focus" })
                Assert.That(screen, Does.Contain(text));
        }
    }

    private static ModelsConfig GlobalModels { get; } = new()
    {
        Enabled = true,
        Parallel = new ParallelConfig { Enabled = true, MaxAgents = 3 },
        Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
        {
            ["big"] = new() { Provider = "claude", Model = "opus", Tier = "deep" },
            ["small"] = new() { Provider = "claude", Model = "haiku", Tier = "fast" },
        },
        Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
        {
            ["implementer"] = new() { Use = "big", Effort = "high", Fallback = new RoleFallbackConfig { Use = "small" } },
        },
    };

    private static async Task<ConfigTuiTestHarness> StartOnModelsAsync(
        ModConfig? mod = null,
        int width = 120,
        int height = 38,
        Action<HostEnvironment>? prepareHost = null,
        IReadOnlyDictionary<string, string>? extraEnvVars = null)
    {
        var harness = ConfigTuiTestHarness.StartMod(
            mod,
            new SubcoreConfig { Models = GlobalModels },
            width: width,
            height: height,
            modView: new ModConfigTuiView(),
            prepareHost: prepareHost,
            extraEnvVars: extraEnvVars);
        await harness.ClickAsync("Model Overrides");
        await harness.Automator.WaitUntilTextAsync("● Model Overrides");
        return harness;
    }

    private static async Task<ModConfig> SaveModAsync(ConfigTuiTestHarness harness)
    {
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilNoTextAsync("[unsaved]");
        return ModConfig.Load(harness.State.ModConfigPath!);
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

        var popupScreen = automator.CreateSnapshot().GetScreenText();
        await automator.EnterAsync();
        await automator.WaitUntilAsync(s => s.GetScreenText() != popupScreen, description: $"picker '{popupMarker}' closes");
    }

    private static string CollapseWhitespace(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
