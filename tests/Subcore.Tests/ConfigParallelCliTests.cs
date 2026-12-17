using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Tests;

public class ConfigParallelCliTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() => _temp = Directory.CreateTempSubdirectory("subcore-parallel-cli-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_temp, recursive: true);

    [Test]
    public void No_arguments_shows_current_setting_without_creating_config_files()
    {
        var modDir = CreateModDir("UntouchedMod");
        var globalPath = GlobalConfigPath();
        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);

        var globalText = Run("config", "parallel");
        var globalJson = Run("config", "parallel", "--json");
        var modText = Run("config", "parallel", "--mod", modDir);
        var modJson = Run("config", "parallel", "--mod", modDir, "--json");

        var globalRoot = JsonDocument.Parse(globalJson.Output).RootElement;
        var modRoot = JsonDocument.Parse(modJson.Output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(globalText.ExitCode, Is.Zero, globalText.Output);
            Assert.That(globalText.Output, Does.Contain("parallel work: off"));
            Assert.That(globalText.Output, Does.Not.Contain("Pass --sync"));
            Assert.That(globalRoot.GetProperty("scope").GetString(), Is.EqualTo("global"));
            Assert.That(globalRoot.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(globalRoot.GetProperty("parallel").GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(globalRoot.GetProperty("parallel").GetProperty("max_agents").GetInt32(), Is.EqualTo(ParallelWork.DefaultMaxAgents));
            Assert.That(File.Exists(globalPath), Is.False);

            Assert.That(modText.ExitCode, Is.Zero, modText.Output);
            Assert.That(modText.Output, Does.Contain("parallel work: off"));
            Assert.That(modText.Output, Does.Not.Contain("Pass --sync"));
            Assert.That(modRoot.GetProperty("scope").GetString(), Is.EqualTo("mod"));
            Assert.That(modRoot.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(modRoot.GetProperty("parallel").GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(modRoot.GetProperty("parallel").GetProperty("max_agents").GetInt32(), Is.EqualTo(ParallelWork.DefaultMaxAgents));
            Assert.That(File.Exists(modConfigPath), Is.False);
        }
    }

    [Test]
    public void On_off_and_max_save_preserve_stored_max_and_keep_routing_off()
    {
        var onWithMax = Run("config", "parallel", "on", "--max", "6");
        Assert.That(onWithMax.ExitCode, Is.Zero, onWithMax.Output);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(onWithMax.Output, Does.Contain("parallel work: on, up to 6 subagents"));
            Assert.That(onWithMax.Output, Does.Contain("Pass --sync"));
        }

        // Repeating the same setting reports changed=false and omits the sync hint.
        var repeatText = Run("config", "parallel", "on", "--max", "6");
        var repeatJson = Run("config", "parallel", "on", "--max", "6", "--json");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(repeatText.ExitCode, Is.Zero, repeatText.Output);
            Assert.That(repeatText.Output, Does.Not.Contain("Pass --sync"));
            Assert.That(JsonDocument.Parse(repeatJson.Output).RootElement.GetProperty("changed").GetBoolean(), Is.False);
        }

        // Turning off keeps the stored max_agents value.
        var off = Run("config", "parallel", "off", "--json");
        Assert.That(off.ExitCode, Is.Zero, off.Output);
        var savedOff = SubcoreConfig.Load(GlobalConfigPath());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(savedOff.Models?.Enabled, Is.False);
            Assert.That(savedOff.Models?.Parallel?.Enabled, Is.False);
            Assert.That(savedOff.Models?.Parallel?.MaxAgents, Is.EqualTo(6));
        }

        // Turning back on without --max resumes with the stored max.
        var onAgain = Run("config", "parallel", "on", "--json");
        Assert.That(onAgain.ExitCode, Is.Zero, onAgain.Output);
        var onAgainParallel = JsonDocument.Parse(onAgain.Output).RootElement.GetProperty("parallel");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(onAgainParallel.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(onAgainParallel.GetProperty("max_agents").GetInt32(), Is.EqualTo(6));
        }

        // Passing --max alone switches it on from off.
        Assert.That(Run("config", "parallel", "off").ExitCode, Is.Zero);
        var maxAlone = Run("config", "parallel", "--max", "8", "--json");
        Assert.That(maxAlone.ExitCode, Is.Zero, maxAlone.Output);
        var maxAloneParallel = JsonDocument.Parse(maxAlone.Output).RootElement.GetProperty("parallel");
        var savedMaxAlone = SubcoreConfig.Load(GlobalConfigPath());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(maxAloneParallel.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(maxAloneParallel.GetProperty("max_agents").GetInt32(), Is.EqualTo(8));
            Assert.That(savedMaxAlone.Models?.Enabled, Is.False);
        }

        // Boundary values 2 and 16 are accepted.
        Assert.That(Run("config", "parallel", "--max", "2").ExitCode, Is.Zero);
        Assert.That(Run("config", "parallel", "--max", "16").ExitCode, Is.Zero);
        Assert.That(SubcoreConfig.Load(GlobalConfigPath()).Models?.Parallel?.MaxAgents, Is.EqualTo(16));
    }

    [Test]
    public void Invalid_max_fails_with_clear_message_and_changes_nothing()
    {
        var globalPath = GlobalConfigPath();

        var tooLow = Run("config", "parallel", "--max", "1", "--json");
        var tooHigh = Run("config", "parallel", "on", "--max", "17", "--json");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(tooLow.ExitCode, Is.EqualTo(1));
            Assert.That(JsonDocument.Parse(tooLow.Output).RootElement.GetProperty("error").GetString(), Does.Contain("2 to 16"));
            Assert.That(tooHigh.ExitCode, Is.EqualTo(1));
            Assert.That(JsonDocument.Parse(tooHigh.Output).RootElement.GetProperty("error").GetString(), Does.Contain("2 to 16"));
            Assert.That(File.Exists(globalPath), Is.False);
        }

        // Existing valid config is untouched when an out-of-range --max is rejected.
        Assert.That(Run("config", "parallel", "on", "--max", "6").ExitCode, Is.Zero);
        var before = File.ReadAllText(globalPath);
        var badUpdate = Run("config", "parallel", "--max", "0", "--json");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(badUpdate.ExitCode, Is.EqualTo(1));
            Assert.That(JsonDocument.Parse(badUpdate.Output).RootElement.GetProperty("error").GetString(), Does.Contain("2 to 16"));
            Assert.That(File.ReadAllText(globalPath), Is.EqualTo(before));
        }
    }

    [Test]
    public void Mod_override_and_inherit_work_and_drop_empty_models_object()
    {
        var modDir = CreateModDir("ParallelMod");
        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);

        Assert.That(Run("config", "parallel", "on", "--max", "6").ExitCode, Is.Zero);

        // Inherit errors: without --mod, or combined with --max.
        var inheritGlobal = Run("config", "parallel", "inherit", "--json");
        var inheritWithMax = Run("config", "parallel", "inherit", "--max", "4", "--mod", modDir, "--json");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(inheritGlobal.ExitCode, Is.EqualTo(1));
            Assert.That(JsonDocument.Parse(inheritGlobal.Output).RootElement.GetProperty("error").GetString(), Does.Contain("--mod"));
            Assert.That(inheritWithMax.ExitCode, Is.EqualTo(1));
            Assert.That(JsonDocument.Parse(inheritWithMax.Output).RootElement.GetProperty("error").GetString(), Does.Contain("--max"));
            Assert.That(File.Exists(modConfigPath), Is.False);
        }

        // Mod overrides global to off without enabling model routing.
        var modOff = Run("config", "parallel", "off", "--mod", modDir);
        Assert.That(modOff.ExitCode, Is.Zero, modOff.Output);
        var savedModOff = ModConfig.Load(modConfigPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modOff.Output, Does.Contain("parallel work: off"));
            Assert.That(modOff.Output, Does.Contain("Pass --sync"));
            Assert.That(savedModOff.Models?.Enabled, Is.Null);
            Assert.That(savedModOff.Models?.Parallel?.Enabled, Is.False);
        }

        // Inherit removes the mod override and leaves no empty "models" object behind.
        var modInherit = Run("config", "parallel", "inherit", "--mod", modConfigPath, "--json");
        Assert.That(modInherit.ExitCode, Is.Zero, modInherit.Output);
        var inheritRoot = JsonDocument.Parse(modInherit.Output).RootElement;
        var savedModInherited = ModConfig.Load(modConfigPath);
        var rawModJson = JsonDocument.Parse(File.ReadAllText(modConfigPath)).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(inheritRoot.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(inheritRoot.GetProperty("parallel").GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(inheritRoot.GetProperty("parallel").GetProperty("max_agents").GetInt32(), Is.EqualTo(6));
            Assert.That(savedModInherited.Models, Is.Null);
            Assert.That(rawModJson.TryGetProperty("models", out _), Is.False);
        }

        // When the mod has other model settings, inherit keeps them and removes only parallel.
        Assert.That(Run("config", "roles", "set", "reviewer", "--provider", "anthropic", "--tier", "balanced", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "parallel", "on", "--max", "10", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "parallel", "inherit", "--mod", modDir).ExitCode, Is.Zero);
        var savedModWithRole = ModConfig.Load(modConfigPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(savedModWithRole.Models, Is.Not.Null);
            Assert.That(savedModWithRole.Models?.Parallel, Is.Null);
            Assert.That(savedModWithRole.Models?.Roles.ContainsKey("reviewer"), Is.True);
        }
    }

    [Test]
    public void Config_show_reports_parallel_setting_for_global_and_mod_in_text_and_json()
    {
        var modDir = CreateModDir("ShowMod");

        var globalDefaultText = Run("config", "show", "--mods-dir", _temp, "--projects-dir", _temp);
        var globalDefaultJson = Run("config", "show", "--json", "--game-dir", _temp, "--mods-dir", _temp, "--projects-dir", _temp);
        var defaultParallel = JsonDocument.Parse(globalDefaultJson.Output).RootElement.GetProperty("models").GetProperty("parallel");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(globalDefaultText.Output, Does.Contain("parallel work: off"));
            Assert.That(defaultParallel.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(defaultParallel.GetProperty("max_agents").GetInt32(), Is.EqualTo(ParallelWork.DefaultMaxAgents));
        }

        Assert.That(Run("config", "parallel", "on", "--max", "6").ExitCode, Is.Zero);

        var globalEnabledText = Run("config", "show", "--mods-dir", _temp, "--projects-dir", _temp);
        var globalEnabledJson = Run("config", "show", "--json", "--game-dir", _temp, "--mods-dir", _temp, "--projects-dir", _temp);
        var enabledParallel = JsonDocument.Parse(globalEnabledJson.Output).RootElement.GetProperty("models").GetProperty("parallel");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(globalEnabledText.Output, Does.Contain("parallel work: on, up to 6 subagents"));
            Assert.That(enabledParallel.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(enabledParallel.GetProperty("max_agents").GetInt32(), Is.EqualTo(6));
        }

        // Mod inherits global parallel setting in config show.
        var modInheritedText = Run("config", "show", "--mod", modDir);
        var modInheritedJson = Run("config", "show", "--mod", modDir, "--json");
        var modInheritedParallel = JsonDocument.Parse(modInheritedJson.Output).RootElement.GetProperty("models").GetProperty("parallel");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modInheritedText.ExitCode, Is.Zero, modInheritedText.Output);
            Assert.That(modInheritedText.Output, Does.Contain("parallel work: on, up to 6 subagents"));
            Assert.That(modInheritedParallel.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(modInheritedParallel.GetProperty("max_agents").GetInt32(), Is.EqualTo(6));
        }

        // Mod overrides to off.
        Assert.That(Run("config", "parallel", "off", "--mod", modDir).ExitCode, Is.Zero);
        var modOffText = Run("config", "show", "--mod", modDir);
        var modOffJson = Run("config", "show", "--mod", modDir, "--json");
        var modOffParallel = JsonDocument.Parse(modOffJson.Output).RootElement.GetProperty("models").GetProperty("parallel");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modOffText.ExitCode, Is.Zero, modOffText.Output);
            Assert.That(modOffText.Output, Does.Contain("parallel work: off"));
            Assert.That(modOffParallel.GetProperty("enabled").GetBoolean(), Is.False);
        }
    }

    [Test]
    public void Roles_reset_all_preserves_parallel_for_global_and_mod()
    {
        var modDir = CreateModDir("ResetParallelMod");
        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);

        Assert.That(Run("config", "roles", "enable").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "alias", "fast", "--provider", "anthropic", "--tier", "fast").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "reviewer", "--use", "fast").ExitCode, Is.Zero);
        Assert.That(Run("config", "parallel", "on", "--max", "6").ExitCode, Is.Zero);

        var resetGlobal = Run("config", "roles", "reset", "--all", "--json");
        Assert.That(resetGlobal.ExitCode, Is.Zero, resetGlobal.Output);
        var globalAfter = SubcoreConfig.Load(GlobalConfigPath());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(JsonDocument.Parse(resetGlobal.Output).RootElement.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(globalAfter.Models, Is.Not.Null);
            Assert.That(globalAfter.Models?.Enabled, Is.False);
            Assert.That(globalAfter.Models?.Aliases, Is.Empty);
            Assert.That(globalAfter.Models?.Roles, Is.Empty);
            Assert.That(globalAfter.Models?.Parallel?.Enabled, Is.True);
            Assert.That(globalAfter.Models?.Parallel?.MaxAgents, Is.EqualTo(6));
        }

        // Running reset --all again when only parallel remains reports changed=false and keeps parallel.
        var resetGlobalAgain = Run("config", "roles", "reset", "--all", "--json");
        Assert.That(resetGlobalAgain.ExitCode, Is.Zero, resetGlobalAgain.Output);
        Assert.That(JsonDocument.Parse(resetGlobalAgain.Output).RootElement.GetProperty("changed").GetBoolean(), Is.False);
        Assert.That(SubcoreConfig.Load(GlobalConfigPath()).Models?.Parallel?.MaxAgents, Is.EqualTo(6));

        // Same for --mod.
        Assert.That(Run("config", "roles", "enable", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "implementer", "--provider", "openai", "--tier", "balanced", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "parallel", "on", "--max", "8", "--mod", modDir).ExitCode, Is.Zero);

        var resetMod = Run("config", "roles", "reset", "--all", "--mod", modDir, "--json");
        Assert.That(resetMod.ExitCode, Is.Zero, resetMod.Output);
        var modAfter = ModConfig.Load(modConfigPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(JsonDocument.Parse(resetMod.Output).RootElement.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(modAfter.Models, Is.Not.Null);
            Assert.That(modAfter.Models?.Enabled, Is.Null);
            Assert.That(modAfter.Models?.Aliases, Is.Empty);
            Assert.That(modAfter.Models?.Roles, Is.Empty);
            Assert.That(modAfter.Models?.Parallel?.Enabled, Is.True);
            Assert.That(modAfter.Models?.Parallel?.MaxAgents, Is.EqualTo(8));
        }
    }

    [Test]
    [Platform("Linux", Reason = "CLI global --sync uses SpecialFolder.UserProfile which ignores HOME/USERPROFILE on Windows")]
    public void Global_sync_updates_host_bundle_and_omits_sync_hint()
    {
        File.WriteAllText(Path.Combine(_temp, ".claude.json"), "{}");

        var syncedText = Run("config", "parallel", "on", "--max", "6", "--sync");
        Assert.That(syncedText.ExitCode, Is.Zero, syncedText.Output);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncedText.Output, Does.Contain("sync:"));
            Assert.That(syncedText.Output, Does.Not.Contain("Pass --sync"));
        }

        var syncedJson = Run("config", "parallel", "on", "--max", "8", "--sync", "--json");
        Assert.That(syncedJson.ExitCode, Is.Zero, syncedJson.Output);
        var syncObj = JsonDocument.Parse(syncedJson.Output).RootElement.GetProperty("sync");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncObj.GetProperty("performed").GetBoolean(), Is.True);
            Assert.That(syncObj.GetProperty("scope").GetString(), Is.EqualTo("global"));
            Assert.That(syncObj.GetProperty("installed").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }
    }

    [Test]
    public void Mod_sync_updates_agents_md_and_skips_when_about_xml_is_missing()
    {
        var modWithAbout = CreateModDir("SyncParallelMod", withAboutXml: true);
        var modWithoutAbout = CreateModDir("NoAboutMod", withAboutXml: false);

        var synced = Run("config", "parallel", "on", "--max", "5", "--mod", modWithAbout, "--sync", "--json");
        Assert.That(synced.ExitCode, Is.Zero, synced.Output);
        var syncObj = JsonDocument.Parse(synced.Output).RootElement.GetProperty("sync");
        var agentsPath = Path.Combine(modWithAbout, "AGENTS.md");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncObj.GetProperty("performed").GetBoolean(), Is.True);
            Assert.That(syncObj.GetProperty("scope").GetString(), Is.EqualTo("mod"));
            Assert.That(syncObj.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(File.Exists(agentsPath), Is.True);
            Assert.That(File.ReadAllText(agentsPath), Does.Contain("Parallel work: on"));
            Assert.That(File.ReadAllText(agentsPath), Does.Contain("up to 5 subagents"));
        }

        var skippedText = Run("config", "parallel", "on", "--mod", modWithoutAbout, "--sync");
        Assert.That(skippedText.ExitCode, Is.Zero, skippedText.Output);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(skippedText.Output, Does.Contain("sync: skipped"));
            Assert.That(skippedText.Output, Does.Not.Contain("Pass --sync"));
        }
    }

    [Test]
    public void Global_change_reports_restart_required_in_text_and_json_only_when_global_changed()
    {
        var modDir = CreateModDir("NoticeMod");

        var initialShow = Run("config", "parallel");
        var initialShowJson = Run("config", "parallel", "--json");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialShow.Output, Does.Not.Contain("Restart any assistants"));
            Assert.That(JsonDocument.Parse(initialShowJson.Output).RootElement.GetProperty("restart_required").GetBoolean(), Is.False);
        }

        var changedText = Run("config", "parallel", "on", "--max", "6");
        var changedJson = Run("config", "parallel", "on", "--max", "7", "--json");
        var unchangedText = Run("config", "parallel", "on", "--max", "7");
        var unchangedJson = Run("config", "parallel", "on", "--max", "7", "--json");
        var modChangedText = Run("config", "parallel", "off", "--mod", modDir);
        var modChangedJson = Run("config", "parallel", "on", "--mod", modDir, "--json");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(changedText.Output, Does.Contain("Restart any assistants already running"));
            Assert.That(JsonDocument.Parse(changedJson.Output).RootElement.GetProperty("restart_required").GetBoolean(), Is.True);

            Assert.That(unchangedText.Output, Does.Not.Contain("Restart any assistants"));
            Assert.That(JsonDocument.Parse(unchangedJson.Output).RootElement.GetProperty("restart_required").GetBoolean(), Is.False);

            Assert.That(modChangedText.Output, Does.Not.Contain("Restart any assistants"));
            Assert.That(JsonDocument.Parse(modChangedJson.Output).RootElement.GetProperty("restart_required").GetBoolean(), Is.False);
        }
    }

    [Test]
    public void Mod_sync_surfaces_agents_md_warnings_in_text_and_json()
    {
        var modDir = CreateModDir("WarningMod", withAboutXml: false);
        var aboutDir = Path.Combine(modDir, "About");
        Directory.CreateDirectory(aboutDir);
        var longName = new string('A', 3000);
        File.WriteAllText(
            Path.Combine(aboutDir, "About.xml"),
            $"<ModMetaData><name>{longName}</name><packageId>test.warningmod</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>");

        var parallelText = Run("config", "parallel", "on", "--max", "6", "--mod", modDir, "--sync");
        var parallelJson = Run("config", "parallel", "on", "--max", "7", "--mod", modDir, "--sync", "--json");
        var rolesText = Run("config", "roles", "enable", "--mod", modDir, "--sync");
        var rolesJson = Run("config", "roles", "disable", "--mod", modDir, "--sync", "--json");

        var parallelWarnings = JsonDocument.Parse(parallelJson.Output).RootElement
            .GetProperty("sync").GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToArray();
        var rolesWarnings = JsonDocument.Parse(rolesJson.Output).RootElement
            .GetProperty("sync").GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToArray();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parallelText.ExitCode, Is.Zero, parallelText.Output);
            Assert.That(parallelText.Output, Does.Contain("warning: "));
            Assert.That(parallelWarnings, Is.Not.Empty);

            Assert.That(rolesText.ExitCode, Is.Zero, rolesText.Output);
            Assert.That(rolesText.Output, Does.Contain("warning: "));
            Assert.That(rolesWarnings, Is.Not.Empty);
        }
    }

    private string GlobalConfigPath() =>
        SubcoreConfig.FilePath(new HostEnvironment(_temp, k => k is "XDG_CONFIG_HOME" or "APPDATA" ? _temp : null));

    private string CreateModDir(string name, bool withAboutXml = false)
    {
        var dir = Path.Combine(_temp, name);
        Directory.CreateDirectory(dir);
        if (withAboutXml)
        {
            var aboutDir = Path.Combine(dir, "About");
            Directory.CreateDirectory(aboutDir);
            File.WriteAllText(
                Path.Combine(aboutDir, "About.xml"),
                $"<ModMetaData><name>{name}</name><packageId>test.{name.ToLowerInvariant()}</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>");
        }

        return dir;
    }

    private (int ExitCode, string Output) Run(params string[] args) => Cli.Run(_temp, args);
}
