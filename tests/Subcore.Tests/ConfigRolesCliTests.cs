using System.Diagnostics;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

public class ConfigRolesCliTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() => _temp = Directory.CreateTempSubdirectory("subcore-roles-cli-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_temp, recursive: true);

    [Test]
    public void Config_show_and_bare_config_preserve_fields_and_include_models_status()
    {
        var bare = Run("config", "--json", "--game-dir", _temp, "--mods-dir", _temp, "--projects-dir", _temp);
        var explicitShow = Run("config", "show", "--json", "--game-dir", _temp, "--mods-dir", _temp, "--projects-dir", _temp);
        var textShow = Run("config", "show", "--mods-dir", _temp, "--projects-dir", _temp);

        var bareJson = JsonDocument.Parse(bare.Output).RootElement;
        var showJson = JsonDocument.Parse(explicitShow.Output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bare.ExitCode, Is.EqualTo(1));
            Assert.That(explicitShow.ExitCode, Is.EqualTo(1));
            Assert.That(bareJson.GetProperty("command").GetString(), Is.EqualTo("config"));
            Assert.That(showJson.GetProperty("command").GetString(), Is.EqualTo("show"));
            Assert.That(showJson.GetProperty("models").GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(showJson.GetProperty("models").GetProperty("configured_aliases").GetInt32(), Is.EqualTo(0));
            Assert.That(showJson.GetProperty("models").GetProperty("configured_roles").GetInt32(), Is.EqualTo(0));
            Assert.That(showJson.TryGetProperty("config", out _), Is.True);
            Assert.That(showJson.TryGetProperty("game", out _), Is.True);
            Assert.That(showJson.TryGetProperty("mods", out _), Is.True);
            Assert.That(showJson.TryGetProperty("projects", out _), Is.True);
            Assert.That(showJson.TryGetProperty("warnings", out _), Is.True);
            Assert.That(textShow.Output, Does.Contain("models   disabled (opt-in)"));
        }

        Assert.That(Run("config", "roles", "enable").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "reviewer", "--provider", "anthropic", "--tier", "balanced").ExitCode, Is.Zero);

        var enabledText = Run("config", "show", "--mods-dir", _temp, "--projects-dir", _temp);
        Assert.That(enabledText.Output, Does.Contain("models   enabled (1 role configured)"));
    }

    [Test]
    public void Roles_show_lists_11_builtin_roles_and_disabled_default()
    {
        var bare = Run("config", "roles", "--json");
        var explicitShow = Run("config", "roles", "show", "--json");
        var text = Run("config", "roles", "show");

        var bareJson = JsonDocument.Parse(bare.Output).RootElement;
        var showJson = JsonDocument.Parse(explicitShow.Output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bare.ExitCode, Is.Zero, bare.Output);
            Assert.That(explicitShow.ExitCode, Is.Zero, explicitShow.Output);
            Assert.That(bareJson.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(showJson.GetProperty("scope").GetString(), Is.EqualTo("global"));
            Assert.That(showJson.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(showJson.GetProperty("roles").GetArrayLength(), Is.EqualTo(11));
            Assert.That(text.Output, Does.Contain("enabled: false"));
            Assert.That(text.Output, Does.Contain("architect"));
            Assert.That(text.Output, Does.Contain("[read-only]"));
            Assert.That(text.Output, Does.Contain("implementer"));
            Assert.That(text.Output, Does.Contain("[read-write]"));
        }
    }

    [Test]
    public void Enable_and_disable_work_for_global_and_mod_configs()
    {
        var modDir = CreateModDir("TestMod");

        var globalEnable = Run("config", "roles", "enable", "--json");
        Assert.That(globalEnable.ExitCode, Is.Zero, globalEnable.Output);
        Assert.That(JsonDocument.Parse(globalEnable.Output).RootElement.GetProperty("enabled").GetBoolean(), Is.True);

        var globalDisable = Run("config", "roles", "disable", "--json");
        Assert.That(globalDisable.ExitCode, Is.Zero, globalDisable.Output);
        Assert.That(JsonDocument.Parse(globalDisable.Output).RootElement.GetProperty("enabled").GetBoolean(), Is.False);

        var modEnable = Run("config", "roles", "enable", "--mod", modDir, "--json");
        Assert.That(modEnable.ExitCode, Is.Zero, modEnable.Output);
        var modEnableJson = JsonDocument.Parse(modEnable.Output).RootElement;
        Assert.That(modEnableJson.GetProperty("scope").GetString(), Is.EqualTo("mod"));
        Assert.That(modEnableJson.GetProperty("enabled").GetBoolean(), Is.True);

        var modDisable = Run("config", "roles", "disable", "--mod", Path.Combine(modDir, ModConfig.FileName), "--json");
        Assert.That(modDisable.ExitCode, Is.Zero, modDisable.Output);
        Assert.That(ModConfig.Load(Path.Combine(modDir, ModConfig.FileName)).Models?.Enabled, Is.False);
    }

    [Test]
    public void Alias_supports_add_chain_list_remove_and_rejects_invalid_states()
    {
        var addBase = Run("config", "roles", "alias", "fast", "--provider", "anthropic", "--model", "claude-haiku-4-5", "--tier", "fast", "--json");
        Assert.That(addBase.ExitCode, Is.Zero, addBase.Output);

        var addChain = Run("config", "roles", "alias", "cheap", "--use", "fast", "--json");
        Assert.That(addChain.ExitCode, Is.Zero, addChain.Output);

        var list = Run("config", "roles", "alias", "--json");
        Assert.That(list.ExitCode, Is.Zero, list.Output);
        var aliasesJson = JsonDocument.Parse(list.Output).RootElement.GetProperty("aliases");
        Assert.That(aliasesJson.GetProperty("fast").GetProperty("model").GetString(), Is.EqualTo("claude-haiku-4-5"));
        Assert.That(aliasesJson.GetProperty("cheap").GetProperty("model").GetString(), Is.EqualTo("claude-haiku-4-5"));

        // Bind a role to 'cheap' so removing 'cheap' is rejected.
        Assert.That(Run("config", "roles", "set", "navigator", "--use", "cheap").ExitCode, Is.Zero);
        var removeInUse = Run("config", "roles", "alias", "cheap", "--remove", "--json");
        Assert.That(removeInUse.ExitCode, Is.EqualTo(1));
        Assert.That(JsonDocument.Parse(removeInUse.Output).RootElement.GetProperty("error").GetString(), Does.Contain("cheap"));

        // Reset navigator, then remove 'cheap' succeeds.
        Assert.That(Run("config", "roles", "reset", "navigator").ExitCode, Is.Zero);
        var removeUnused = Run("config", "roles", "alias", "cheap", "--remove", "--json");
        Assert.That(removeUnused.ExitCode, Is.Zero, removeUnused.Output);

        // Circular alias is rejected.
        Assert.That(Run("config", "roles", "alias", "loop_a", "--use", "fast").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "alias", "loop_b", "--use", "loop_a").ExitCode, Is.Zero);
        var circular = Run("config", "roles", "alias", "loop_a", "--use", "loop_b", "--json");
        Assert.That(circular.ExitCode, Is.EqualTo(1));
        Assert.That(JsonDocument.Parse(circular.Output).RootElement.GetProperty("error").GetString(), Does.Contain("Circular alias"));

        // Empty alias is rejected.
        var empty = Run("config", "roles", "alias", "broken", "--json");
        Assert.That(empty.ExitCode, Is.EqualTo(1));
        Assert.That(JsonDocument.Parse(empty.Output).RootElement.GetProperty("error").GetString(), Does.Contain("Empty target"));
    }

    [Test]
    public void Set_supports_alias_inline_fallbacks_readonly_and_validation()
    {
        Assert.That(Run("config", "roles", "alias", "deep_claude", "--provider", "anthropic", "--model", "claude-opus-4-6", "--tier", "deep", "--effort", "high").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "alias", "backup_fast", "--provider", "openai", "--model", "gpt-5-mini", "--tier", "fast").ExitCode, Is.Zero);

        var setViaAlias = Run("config", "roles", "set", "architect", "--use", "deep_claude", "--fallback", "backup_fast", "--json");
        Assert.That(setViaAlias.ExitCode, Is.Zero, setViaAlias.Output);
        var architectRole = JsonDocument.Parse(setViaAlias.Output).RootElement.GetProperty("role");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(architectRole.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(architectRole.GetProperty("target").GetProperty("alias_name").GetString(), Is.EqualTo("deep_claude"));
            Assert.That(architectRole.GetProperty("fallback").GetProperty("alias_name").GetString(), Is.EqualTo("backup_fast"));
        }

        // Reject --read-only false on architect.
        var architectWritable = Run("config", "roles", "set", "architect", "--read-only", "false", "--json");
        Assert.That(architectWritable.ExitCode, Is.EqualTo(1));
        Assert.That(JsonDocument.Parse(architectWritable.Output).RootElement.GetProperty("error").GetString(), Does.Contain("strictly read-only"));

        // Inline target + inline fallback on implementer, then clear fallback while preserving target.
        var setInline = Run(
            "config", "roles", "set", "implementer",
            "--provider", "openai", "--model", "gpt-5.4", "--tier", "balanced", "--effort", "medium",
            "--fallback-provider", "anthropic", "--fallback-tier", "fast",
            "--read-only", "true",
            "--json");
        Assert.That(setInline.ExitCode, Is.Zero, setInline.Output);

        var clearFallback = Run("config", "roles", "set", "implementer", "--clear-fallback", "--json");
        Assert.That(clearFallback.ExitCode, Is.Zero, clearFallback.Output);
        var implRole = JsonDocument.Parse(clearFallback.Output).RootElement.GetProperty("role");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(implRole.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(implRole.GetProperty("target").GetProperty("model").GetString(), Is.EqualTo("gpt-5.4"));
            Assert.That(implRole.GetProperty("fallback").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        // Reject missing alias.
        var missingAlias = Run("config", "roles", "set", "reviewer", "--use", "does_not_exist", "--json");
        Assert.That(missingAlias.ExitCode, Is.EqualTo(1));
        Assert.That(JsonDocument.Parse(missingAlias.Output).RootElement.GetProperty("error").GetString(), Does.Contain("does_not_exist"));
    }

    [Test]
    public void Mod_override_merges_with_global_aliases_and_reports_sources()
    {
        var modDir = CreateModDir("MergeMod");
        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);

        Assert.That(Run("config", "roles", "enable").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "alias", "global_fast", "--provider", "anthropic", "--tier", "fast").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "reviewer", "--use", "global_fast").ExitCode, Is.Zero);

        // Mod overrides implementer using the global alias, and adds a mod-local alias.
        Assert.That(Run("config", "roles", "alias", "mod_deep", "--provider", "openai", "--tier", "deep", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "implementer", "--use", "global_fast", "--fallback", "mod_deep", "--mod", modConfigPath).ExitCode, Is.Zero);

        var show = Run("config", "roles", "show", "--mod", modDir, "--json");
        Assert.That(show.ExitCode, Is.Zero, show.Output);
        var roles = JsonDocument.Parse(show.Output).RootElement.GetProperty("roles").EnumerateArray().ToList();

        var implementer = roles.Single(r => r.GetProperty("role").GetString() == "implementer");
        var reviewer = roles.Single(r => r.GetProperty("role").GetString() == "reviewer");
        var designer = roles.Single(r => r.GetProperty("role").GetString() == "designer");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(implementer.GetProperty("source").GetString(), Is.EqualTo("mod"));
            Assert.That(reviewer.GetProperty("source").GetString(), Is.EqualTo("global"));
            Assert.That(designer.GetProperty("source").GetString(), Is.EqualTo("inherit"));
        }
    }

    [Test]
    public void Reset_clears_single_role_or_all_in_global_and_mod_configs()
    {
        var modDir = CreateModDir("ResetMod");

        Assert.That(Run("config", "roles", "enable").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "reviewer", "--provider", "anthropic", "--tier", "balanced").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "designer", "--provider", "openai", "--tier", "balanced").ExitCode, Is.Zero);

        var resetOne = Run("config", "roles", "reset", "reviewer", "--json");
        Assert.That(resetOne.ExitCode, Is.Zero, resetOne.Output);
        Assert.That(JsonDocument.Parse(resetOne.Output).RootElement.GetProperty("changed").GetBoolean(), Is.True);

        var resetMissing = Run("config", "roles", "reset", "reviewer", "--json");
        Assert.That(resetMissing.ExitCode, Is.Zero, resetMissing.Output);
        Assert.That(JsonDocument.Parse(resetMissing.Output).RootElement.GetProperty("changed").GetBoolean(), Is.False);

        var resetAll = Run("config", "roles", "reset", "--all", "--json");
        Assert.That(resetAll.ExitCode, Is.Zero, resetAll.Output);
        Assert.That(JsonDocument.Parse(resetAll.Output).RootElement.GetProperty("changed").GetBoolean(), Is.True);

        var globalCfg = SubcoreConfig.Load(SubcoreConfig.FilePath(new HostEnvironment(_temp, k => k is "XDG_CONFIG_HOME" or "APPDATA" ? _temp : null)));
        Assert.That(globalCfg.Models, Is.Null);

        // Same for --mod
        Assert.That(Run("config", "roles", "set", "implementer", "--provider", "openai", "--tier", "deep", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "reset", "implementer", "--mod", modDir).ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "reset", "--all", "--mod", modDir).ExitCode, Is.Zero);

        var modCfg = ModConfig.Load(Path.Combine(modDir, ModConfig.FileName));
        Assert.That(modCfg.Models, Is.Null);
    }

    [Test]
    [Platform("Linux", Reason = "CLI global --sync uses SpecialFolder.UserProfile which ignores HOME/USERPROFILE on Windows")]
    public void Global_sync_updates_fake_global_host()
    {
        // Global --sync: create fake Claude Code state in temp HOME.
        File.WriteAllText(Path.Combine(_temp, ".claude.json"), "{}");

        var globalSync = Run("config", "roles", "enable", "--sync", "--json");
        Assert.That(globalSync.ExitCode, Is.Zero, globalSync.Output);
        var globalJson = JsonDocument.Parse(globalSync.Output).RootElement;
        var syncObj = globalJson.GetProperty("sync");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncObj.GetProperty("performed").GetBoolean(), Is.True);
            Assert.That(syncObj.GetProperty("scope").GetString(), Is.EqualTo("global"));
            Assert.That(syncObj.GetProperty("installed").GetInt32(), Is.GreaterThanOrEqualTo(1));
            Assert.That(Directory.Exists(Path.Combine(_temp, ".claude", "skills", "subcore")), Is.True);
        }
    }

    [Test]
    public void Mod_sync_updates_mod_agents_md()
    {
        // Mod --sync: creates/updates AGENTS.md in mod directory with About/About.xml and resolves global models.
        Assert.That(Run("config", "roles", "enable").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "alias", "neon", "--provider", "antigravity", "--model", "gemini-4-neon", "--thinking", "medium").ExitCode, Is.Zero);
        Assert.That(Run("config", "roles", "set", "architect", "--use", "neon", "--thinking", "xhigh").ExitCode, Is.Zero);

        var modDir = CreateModDir("SyncMod", withAboutXml: true);
        var modSync = Run("config", "roles", "enable", "--mod", modDir, "--sync", "--json");
        Assert.That(modSync.ExitCode, Is.Zero, modSync.Output);
        var modSyncObj = JsonDocument.Parse(modSync.Output).RootElement.GetProperty("sync");
        var agentsPath = Path.Combine(modDir, "AGENTS.md");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modSyncObj.GetProperty("performed").GetBoolean(), Is.True);
            Assert.That(modSyncObj.GetProperty("scope").GetString(), Is.EqualTo("mod"));
            Assert.That(modSyncObj.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(modSyncObj.GetProperty("status").GetString(), Is.EqualTo("up_to_date"));
            Assert.That(File.Exists(agentsPath), Is.True);
            Assert.That(File.ReadAllText(agentsPath), Does.Contain("Model routing: enabled via global config"));
        }

        // Mod role referencing a global alias also syncs cleanly via GlobalModels.
        var modRoleSync = Run("config", "roles", "set", "implementer", "--use", "neon", "--thinking", "medium", "--mod", modDir, "--sync", "--json");
        Assert.That(modRoleSync.ExitCode, Is.Zero, modRoleSync.Output);
        Assert.That(File.ReadAllText(agentsPath), Does.Contain("implementer=antigravity/gemini-4-neon(medium)"));
    }

    [Test]
    public void Set_supports_thinking_override_on_alias_partial_update_and_clear_thinking()
    {
        Assert.That(Run("config", "roles", "alias", "neon", "--provider", "antigravity", "--model", "gemini-4-neon", "--thinking", "medium").ExitCode, Is.Zero);

        var archRes = Run("config", "roles", "set", "architect", "--use", "neon", "--thinking", "xhigh", "--json");
        Assert.That(archRes.ExitCode, Is.Zero, archRes.Output);
        var revRes = Run("config", "roles", "set", "reviewer", "--use", "neon", "--thinking", "medium", "--json");
        Assert.That(revRes.ExitCode, Is.Zero, revRes.Output);

        var archTarget = JsonDocument.Parse(archRes.Output).RootElement.GetProperty("role").GetProperty("target");
        var revTarget = JsonDocument.Parse(revRes.Output).RootElement.GetProperty("role").GetProperty("target");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(archTarget.GetProperty("alias_name").GetString(), Is.EqualTo("neon"));
            Assert.That(archTarget.GetProperty("effort").GetString(), Is.EqualTo("xhigh"));
            Assert.That(revTarget.GetProperty("alias_name").GetString(), Is.EqualTo("neon"));
            Assert.That(revTarget.GetProperty("effort").GetString(), Is.EqualTo("medium"));
        }

        // Update only --thinking low on existing alias-backed role preserves use and updates effort.
        var updateOnly = Run("config", "roles", "set", "architect", "--thinking", "low", "--json");
        Assert.That(updateOnly.ExitCode, Is.Zero, updateOnly.Output);
        var updatedTarget = JsonDocument.Parse(updateOnly.Output).RootElement.GetProperty("role").GetProperty("target");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(updatedTarget.GetProperty("alias_name").GetString(), Is.EqualTo("neon"));
            Assert.That(updatedTarget.GetProperty("effort").GetString(), Is.EqualTo("low"));
        }

        // --clear-thinking clears per-role effort override back to alias default.
        var cleared = Run("config", "roles", "set", "architect", "--clear-thinking", "--json");
        Assert.That(cleared.ExitCode, Is.Zero, cleared.Output);
        var clearedTarget = JsonDocument.Parse(cleared.Output).RootElement.GetProperty("role").GetProperty("target");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(clearedTarget.GetProperty("alias_name").GetString(), Is.EqualTo("neon"));
            Assert.That(clearedTarget.GetProperty("effort").GetString(), Is.EqualTo("medium"));
        }
    }

    [Test]
    public void Mod_flag_rejects_arbitrary_non_subcore_json_file_without_modifying_it()
    {
        var unrelatedPath = Path.Combine(_temp, "unrelated.json");
        const string originalContent = """{"hello":"world"}""";
        File.WriteAllText(unrelatedPath, originalContent);

        var res = Run("config", "roles", "set", "artist", "--provider", "claude", "--tier", "deep", "--mod", unrelatedPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.ExitCode, Is.Not.Zero);
            Assert.That(File.ReadAllText(unrelatedPath), Is.EqualTo(originalContent));
        }

        if (!OperatingSystem.IsWindows())
        {
            var upperCasePath = Path.Combine(_temp, "SUBCORE.JSON");
            File.WriteAllText(upperCasePath, originalContent);
            var upperRes = Run("config", "roles", "set", "artist", "--provider", "claude", "--tier", "deep", "--mod", upperCasePath);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(upperRes.ExitCode, Is.Not.Zero);
                Assert.That(File.ReadAllText(upperCasePath), Is.EqualTo(originalContent));
            }
        }
    }

    [Test]
    public void Mod_sync_preserves_existing_cli_mode_and_does_not_create_claude_md()
    {
        var modDir = CreateModDir("CliModeMod", withAboutXml: true);
        var init = Run("agents", "init", modDir, "--mode", "cli", "--shims", "none");
        Assert.That(init.ExitCode, Is.Zero, init.Output);

        var claudePath = Path.Combine(modDir, "CLAUDE.md");
        var agentsPath = Path.Combine(modDir, "AGENTS.md");
        Assert.That(File.Exists(claudePath), Is.False);
        Assert.That(AgentsFileGenerator.DetectExistingMode(agentsPath), Is.EqualTo(AgentsToolMode.Cli));

        Assert.That(Run("config", "roles", "enable", "--mod", modDir).ExitCode, Is.Zero);
        var setSync = Run("config", "roles", "set", "artist", "--provider", "claude", "--tier", "deep", "--mod", modDir, "--sync", "--json");
        Assert.That(setSync.ExitCode, Is.Zero, setSync.Output);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(File.Exists(claudePath), Is.False);
            Assert.That(AgentsFileGenerator.DetectExistingMode(agentsPath), Is.EqualTo(AgentsToolMode.Cli));
            Assert.That(File.ReadAllText(agentsPath), Does.Contain("artist=claude|deep"));
        }
    }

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

    private (int ExitCode, string Output) Run(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "subcore.dll"), .. args])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["HOME"] = _temp;
        start.Environment["XDG_CONFIG_HOME"] = _temp;
        start.Environment["XDG_CACHE_HOME"] = _temp;
        start.Environment["XDG_RUNTIME_DIR"] = _temp;
        start.Environment["APPDATA"] = _temp;
        start.Environment["LOCALAPPDATA"] = _temp;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
