using System.Runtime.Versioning;
using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;

namespace Subcore.Tests.Tui;

public class ConfigTuiPathsAndProfilesTests
{
    private static IReadOnlyList<IConfigTuiTab> CreateTabs() =>
    [
        new PathsTab(),
        new TestProfilesTab(),
    ];

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_renders_resolved_sources_and_live_rimworld_validation()
    {
        using var game = new FakeGame();
        game.Write("game/SteamBuild.txt", "1234567");

        var validConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
        };

        await using (var validHarness = ConfigTuiTestHarness.StartGlobal(validConfig, tabs: CreateTabs()))
        {
            await validHarness.Automator.WaitUntilTextAsync("game_dir");
            await validHarness.Automator.WaitUntilTextAsync("config.json");
            await validHarness.Automator.WaitUntilTextAsync("[ok (1.7.5028");
            await validHarness.Automator.WaitUntilTextAsync("RimWorld 1.7.5028");
            await validHarness.Automator.WaitUntilTextAsync("mods_dir");
            await validHarness.Automator.WaitUntilTextAsync("projects_dir");
            await validHarness.Automator.WaitUntilTextAsync("docs_site_path");
        }

        var missingGameDir = Path.Combine(game.Temp, "does-not-exist");
        var invalidConfig = new SubcoreConfig
        {
            GameDir = missingGameDir,
        };

        await using var invalidHarness = ConfigTuiTestHarness.StartGlobal(invalidConfig, tabs: CreateTabs());
        await invalidHarness.Automator.WaitUntilTextAsync("game_dir");
        await invalidHarness.Automator.WaitUntilTextAsync("[invalid]");
        await invalidHarness.Automator.WaitUntilTextAsync("Directory does not exist");
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_edit_reset_to_auto_detect_ignore_projects_and_save()
    {
        using var game = new FakeGame();
        var customProjectsDir = Path.Combine(game.Temp, "custom-projects");
        var customDocsDir = Path.Combine(game.Temp, "custom-docs");
        Directory.CreateDirectory(customProjectsDir);
        Directory.CreateDirectory(customDocsDir);

        var initialConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
            DocsSitePath = customDocsDir,
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("[ok (1.7.5028");

        // Tab into path list (0: game_dir) -> move down twice to projects_dir (index 2).
        await harness.Automator.TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Editing Projects Dir (projects_dir)");

        // Tab into the configured value TextBox for projects_dir and type customProjectsDir.
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync(customProjectsDir);
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        // Tab to Reset button, then ignore_projects list, Remove button, new ignore TextBox.
        await harness.Automator.TabAsync(); // Reset button
        await harness.Automator.TabAsync(); // ignore_projects list
        await harness.Automator.TabAsync(); // Remove button
        await harness.Automator.TabAsync(); // new ignore TextBox
        await harness.Automator.TypeAsync("ScratchMod");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'ScratchMod' to ignore_projects");

        // Save with Ctrl+S and verify projects_dir and ignore_projects persisted.
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var savedAfterEdit = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(savedAfterEdit.ProjectsDir, Is.EqualTo(customProjectsDir));
        Assert.That(savedAfterEdit.DocsSitePath, Is.EqualTo(customDocsDir));
        Assert.That(savedAfterEdit.IgnoreProjects, Is.EqualTo(new[] { "ScratchMod" }));

        // Shift+Tab x5 from new ignore TextBox back to Paths list (Remove -> ignore_projects -> Reset -> Path Editor -> Paths list).
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Editing Docs Site Path (docs_site_path)");

        // Press 'r' on the focused path list to reset docs_site_path to auto-detect (null).
        await harness.Automator.KeyAsync(Hex1bKey.R);
        await harness.Automator.WaitUntilTextAsync("Reset docs_site_path to auto-detect");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var savedAfterReset = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(savedAfterReset.DocsSitePath, Is.Null);
        Assert.That(savedAfterReset.ProjectsDir, Is.EqualTo(customProjectsDir));
        Assert.That(savedAfterReset.IgnoreProjects, Is.EqualTo(new[] { "ScratchMod" }));
    }

    [Test]
    public async Task Test_profiles_tab_create_invalid_name_validation_rename_delete_and_save()
    {
        await using var harness = ConfigTuiTestHarness.StartGlobal(tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Profiles (0)");
        await harness.Automator.WaitUntilTextAsync("\"default\" works implicitly");

        // Focus is on profiles list -> Tab once to new profile TextBox.
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("Bad Name!");
        await harness.Automator.EnterAsync();

        await harness.Automator.WaitUntilTextAsync("is invalid");
        Assert.That(harness.State.DraftConfig.Profiles, Is.Empty);

        // Clear the invalid name and type a valid one.
        for (var i = 0; i < "Bad Name!".Length; i++)
            await harness.Automator.KeyAsync(Hex1bKey.Backspace);

        await harness.Automator.TypeAsync("harmony-test");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added profile 'harmony-test'");
        await harness.Automator.WaitUntilTextAsync("Mods in 'harmony-test' (0)");

        // Switch D1 -> D2 -> Tab x3 (lands on Manual Mod ID TextBox), then Shift+Tab x7 to Rename TextBox.
        await harness.Automator.TabAsync();
        await harness.Automator.KeyAsync(Hex1bKey.D1);
        await harness.Automator.WaitUntilTextAsync("Paths");
        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Mods in 'harmony-test' (0)");
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        for (var i = 0; i < 7; i++)
            await harness.Automator.Shift().TabAsync();
        for (var i = 0; i < "harmony-test".Length; i++)
            await harness.Automator.KeyAsync(Hex1bKey.Backspace);

        await harness.Automator.TypeAsync("harmony-v2");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Renamed profile 'harmony-test' to 'harmony-v2'");
        await harness.Automator.WaitUntilTextAsync("Mods in 'harmony-v2' (0)");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var savedAfterRename = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(savedAfterRename.Profiles.ContainsKey("harmony-v2"), Is.True);
        Assert.That(savedAfterRename.Profiles.ContainsKey("harmony-test"), Is.False);

        // Tab: Rename button -> Delete Profile button, then press Enter to delete.
        await harness.Automator.TabAsync();
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Deleted profile 'harmony-v2'");
        await harness.Automator.WaitUntilTextAsync("Profiles (0)");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var savedAfterDelete = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(savedAfterDelete.Profiles, Is.Empty);
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Test_profiles_tab_mod_picker_from_mods_dir_and_manual_entry()
    {
        using var game = new FakeGame();
        var modsDir = Path.Combine(game.Temp, "mods");
        Directory.CreateDirectory(modsDir);

        WriteModWithAbout(modsDir, "Harmony", "brrainz.harmony", "Harmony");
        WriteModWithAbout(modsDir, "CoolMod", "author.coolmod", "Cool Mod");

        var initialConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
            ModsDir = modsDir,
            Profiles = new Dictionary<string, ProfileConfig>(StringComparer.Ordinal)
            {
                ["dev"] = new ProfileConfig(),
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Mods in 'dev' (0)");
        await harness.Automator.WaitUntilTextAsync("Installed Mods (2)");
        await harness.Automator.WaitUntilTextAsync("author.coolmod");
        await harness.Automator.WaitUntilTextAsync("brrainz.harmony");

        // Navigate from Profiles list (already focused) to the manual mod ID TextBox and add "custom.extra".
        // 1: New profile TextBox
        // 2: Add Profile button
        // 3: Rename TextBox
        // 4: Rename button
        // 5: Delete Profile button
        // 6: Profile Mods list
        // 7: Remove Mod button
        // 8: Move Up button
        // 9: Move Down button
        // 10: Manual Mod ID TextBox
        for (var i = 0; i < 14; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.TypeAsync("custom.extra");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'custom.extra' to 'dev'");

        // Shift+Tab x3 from Manual Mod ID TextBox to Remove Mod button (Move Down -> Move Up -> Remove Mod).
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.Shift().TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Removed 'custom.extra' from 'dev'");
        await harness.Automator.WaitUntilTextAsync("Mods in 'dev' (0)");

        // Tab x5 from Remove Mod button to Installed Mods list (Move Up -> Move Down -> Manual Mod ID -> Add Mod ID -> Installed Mods).
        for (var i = 0; i < 5; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.DownAsync(); // select brrainz.harmony
        await harness.Automator.EnterAsync(); // OnItemActivated toggles brrainz.harmony
        await harness.Automator.WaitUntilTextAsync("Added 'brrainz.harmony' to 'dev'");
        await harness.Automator.WaitUntilTextAsync("Mods in 'dev' (1)");

        await harness.Automator.UpAsync(); // select author.coolmod
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'author.coolmod' to 'dev'");
        await harness.Automator.WaitUntilTextAsync("Mods in 'dev' (2)");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.Profiles["dev"].Mods, Is.EqualTo(new[] { "brrainz.harmony", "author.coolmod" }));
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_enter_is_non_destructive_and_tab_switch_preserves_selected_index_for_r_reset()
    {
        using var game = new FakeGame();
        var customModsDir = Path.Combine(game.Temp, "custom-mods");
        Directory.CreateDirectory(customModsDir);

        var initialConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
            ModsDir = customModsDir,
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths (4) — r: Reset");
        await harness.Automator.WaitUntilTextAsync("[ok (1.7.5028");

        // Tab into Paths list (index 0: game_dir) and press Enter — must NOT wipe game_dir.
        await harness.Automator.TabAsync();
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Editing Game Dir (game_dir)");
        Assert.That(harness.State.DraftConfig.GameDir, Is.EqualTo(game.Folder));

        // Move to mods_dir (index 1), switch to Test Profiles and back, then press 'r'.
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Editing Mods Dir (mods_dir)");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Profiles (0)");
        await harness.Automator.KeyAsync(Hex1bKey.D1);
        await harness.Automator.WaitUntilTextAsync("Editing Mods Dir (mods_dir)");

        for (var i = 0; i < 3; i++)
            await harness.Automator.Shift().TabAsync();
        await harness.Automator.KeyAsync(Hex1bKey.R);
        await harness.Automator.WaitUntilTextAsync("Reset mods_dir to auto-detect");

        Assert.That(harness.State.DraftConfig.ModsDir, Is.Null);
        Assert.That(harness.State.DraftConfig.GameDir, Is.EqualTo(game.Folder));
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_trims_whitespace_padded_path_on_save()
    {
        using var game = new FakeGame();
        var initialConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("[ok (1.7.5028");

        await harness.Automator.TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Editing Projects Dir (projects_dir)");

        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("  /tmp/trimmed  ");
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");

        var saved = SubcoreConfig.Load(harness.State.GlobalConfigPath);
        Assert.That(saved.ProjectsDir, Is.EqualTo("/tmp/trimmed"));
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_renders_cleanly_at_80x24()
    {
        using var game = new FakeGame();
        var validConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(validConfig, width: 80, height: 24, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths (4) — r: Reset");
        await harness.Automator.WaitUntilTextAsync("Path Editor");
        await harness.Automator.WaitUntilTextAsync("Details: Game Dir");
        await harness.Automator.WaitUntilTextAsync("Ignored Projects (0)");

        var screen = harness.GetScreenText();
        Assert.That(screen, Does.Contain("game_dir"));
        Assert.That(screen, Does.Contain("Editing Game Dir"));
    }

    [Test]
    public async Task Test_profiles_tab_deleting_last_profile_keeps_list_cursor_and_target_in_sync()
    {
        var initialConfig = new SubcoreConfig
        {
            Profiles = new Dictionary<string, ProfileConfig>(StringComparer.Ordinal)
            {
                ["alpha"] = new ProfileConfig(),
                ["beta"] = new ProfileConfig(),
                ["gamma"] = new ProfileConfig(),
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Profiles (3)");
        await harness.Automator.WaitUntilTextAsync("Mods in 'alpha' (0)");

        // Shift+Tab into Profiles list (index 0: "alpha"); move down twice to "gamma".
        for (var i = 0; i < 6; i++)
            await harness.Automator.Shift().TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Mods in 'gamma' (0)");

        // Tab x5 to Delete Profile button (New profile -> Add Profile -> Rename -> Rename btn -> Delete Profile).
        for (var i = 0; i < 5; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Deleted profile 'gamma'");
        await harness.Automator.WaitUntilTextAsync("Profiles (2)");
        await harness.Automator.WaitUntilTextAsync("Mods in 'alpha' (0)");
        Assert.That(harness.State.DraftConfig.Profiles.Keys, Is.EquivalentTo(new[] { "alpha", "beta" }));

        // Pressing Enter again on Delete Profile deletes "alpha" (matching both cursor and target), leaving "beta".
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Deleted profile 'alpha'");
        await harness.Automator.WaitUntilTextAsync("Profiles (1)");
        await harness.Automator.WaitUntilTextAsync("Mods in 'beta' (0)");
        Assert.That(harness.State.DraftConfig.Profiles.Keys, Is.EquivalentTo(new[] { "beta" }));
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_sequential_add_ignore_submits_do_not_concatenate_stale_text()
    {
        using var game = new FakeGame();
        var initialConfig = new SubcoreConfig
        {
            GameDir = game.Folder,
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths (4) — r: Reset");

        // Tab to Paths list -> Path Editor -> Reset -> ignore_projects list -> Remove -> Add Ignore TextBox.
        for (var i = 0; i < 6; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.TypeAsync("ScratchMod");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'ScratchMod' to ignore_projects");

        await harness.Automator.TypeAsync("SecondMod");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'SecondMod' to ignore_projects");

        Assert.That(harness.State.DraftConfig.IgnoreProjects, Is.EqualTo(new[] { "ScratchMod", "SecondMod" }));
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task Paths_tab_switching_from_empty_to_populated_path_places_cursor_at_end()
    {
        var initialConfig = new SubcoreConfig
        {
            ProjectsDir = "/tmp/projects",
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Editing Game Dir (game_dir)");

        // Tab into Paths list (0: game_dir, empty) -> move down twice to projects_dir (2: "/tmp/projects").
        await harness.Automator.TabAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.DownAsync();
        await harness.Automator.WaitUntilTextAsync("Editing Projects Dir (projects_dir)");

        // Tab into configured value TextBox and type "/sub"; cursor should be at end so it appends.
        await harness.Automator.TabAsync();
        await harness.Automator.TypeAsync("/sub");
        await harness.Automator.WaitUntilTextAsync("[unsaved]");

        Assert.That(harness.State.DraftConfig.ProjectsDir, Is.EqualTo("/tmp/projects/sub"));
    }

    [Test]
    public async Task Test_profiles_tab_sequential_new_profile_and_manual_mod_submits_do_not_concatenate()
    {
        var initialConfig = new SubcoreConfig
        {
            Profiles = new Dictionary<string, ProfileConfig>(StringComparer.Ordinal)
            {
                ["alpha"] = new ProfileConfig(),
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Profiles (1)");

        // Initial focus is on Profile Mods list; Shift+Tab x5 to New profile TextBox
        // (Delete Profile -> Rename btn -> Rename TextBox -> Add Profile btn -> New profile TextBox).
        for (var i = 0; i < 5; i++)
            await harness.Automator.Shift().TabAsync();
        await harness.Automator.TypeAsync("beta");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added profile 'beta'");

        await harness.Automator.TypeAsync("gamma");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added profile 'gamma'");

        Assert.That(harness.State.DraftConfig.Profiles.Keys, Is.EquivalentTo(new[] { "alpha", "beta", "gamma" }));

        // Tab from New profile TextBox to Manual Mod ID TextBox:
        // Add Profile -> Rename -> Rename btn -> Delete Profile -> Profile Mods -> Remove Mod -> Move Up -> Move Down -> Manual Mod ID.
        for (var i = 0; i < 9; i++)
            await harness.Automator.TabAsync();

        await harness.Automator.TypeAsync("mod.one");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'mod.one' to 'gamma'");

        await harness.Automator.TypeAsync("mod.two");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Added 'mod.two' to 'gamma'");

        Assert.That(harness.State.DraftConfig.Profiles["gamma"].Mods, Is.EqualTo(new[] { "mod.one", "mod.two" }));
    }

    [Test]
    public async Task Test_profiles_tab_malformed_mods_dir_renders_cleanly_without_throwing()
    {
        var initialConfig = new SubcoreConfig
        {
            ModsDir = "/tmp/bad\0path",
            Profiles = new Dictionary<string, ProfileConfig>(StringComparer.Ordinal)
            {
                ["dev"] = new ProfileConfig(),
            },
        };

        await using var harness = ConfigTuiTestHarness.StartGlobal(initialConfig, tabs: CreateTabs());
        await harness.Automator.WaitUntilTextAsync("Paths");

        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Profiles (1)");
        await harness.Automator.WaitUntilTextAsync("No mods discovered in mods_dir");
    }

    private static void WriteModWithAbout(string modsDir, string folderName, string packageId, string name)
    {
        var aboutDir = Path.Combine(modsDir, folderName, "About");
        Directory.CreateDirectory(aboutDir);
        File.WriteAllText(
            Path.Combine(aboutDir, "About.xml"),
            $"""
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);
    }
}
