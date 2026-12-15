using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

public class T3CodeBundleTests
{
    private string _root = null!;
    private string _home = null!;
    private string _t3BaseDir = null!;
    private string _bundleRoot = null!;
    private HostEnvironment _host = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-t3-bundle-").FullName;
        _home = Path.Combine(_root, "home");
        _t3BaseDir = Path.Combine(_home, ".t3");
        _bundleRoot = Path.Combine(_home, ".agents", "skills", "subcore");
        Directory.CreateDirectory(_home);
        _host = new HostEnvironment(_home, _ => null);
    }

    [TearDown]
    public void TearDown()
    {
        if (!Directory.Exists(_root))
            return;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        foreach (var entry in Directory.EnumerateFileSystemEntries(_root, "*", options))
        {
            try
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var rootAttrs = File.GetAttributes(_root);
        if ((rootAttrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(_root, rootAttrs & ~FileAttributes.ReadOnly);

        Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void ClaudeCode_without_mcp_config_omits_mcp_json_while_preserving_plugin_skills_rules_and_agents()
    {
        var mcp = new McpServerCommand(Path.Combine(_root, "bin", _host.IsWindows ? "subcore-mcp.exe" : "subcore-mcp"), []);
        var withMcp = PluginBundle.ClaudeCode(mcp);
        var withMcpExplicit = PluginBundle.ClaudeCode(mcp, includeMcpConfig: true);
        var withoutMcp = PluginBundle.ClaudeCode(mcp, includeMcpConfig: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withMcp.Files.Keys, Is.EquivalentTo(withMcpExplicit.Files.Keys));
            Assert.That(withMcp.Files.ContainsKey(".mcp.json"), Is.True);
            Assert.That(withoutMcp.Files.ContainsKey(".mcp.json"), Is.False);
            Assert.That(withoutMcp.Files.ContainsKey(".claude-plugin/plugin.json"), Is.True);
            Assert.That(withoutMcp.Files.ContainsKey("rules/AGENTS.md"), Is.True);
            Assert.That(
                withoutMcp.Files.Keys.Count(k => k.StartsWith("skills/", StringComparison.Ordinal) && k.EndsWith("/SKILL.md", StringComparison.Ordinal)),
                Is.EqualTo(24));
            Assert.That(
                withoutMcp.Files.Keys.Count(k => k.StartsWith("agents/", StringComparison.Ordinal) && k.EndsWith(".md", StringComparison.Ordinal)),
                Is.EqualTo(7));
            Assert.That(
                withoutMcp.Files.Keys,
                Is.EquivalentTo(withMcp.Files.Keys.Where(k => k != ".mcp.json")));
        }
    }

    [Test]
    public void Named_skills_and_claude_agents_are_namespaced_and_preserve_lazy_references()
    {
        var agSkills = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: true);
        var ccSkills = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: false);
        var claudeAgents = PluginBundle.T3CodeClaudeAgentFiles();
        var portable = PluginBundle.T3CodePortableBundle();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(agSkills.Count, Is.EqualTo(24));
            Assert.That(ccSkills.Count, Is.EqualTo(24));
            Assert.That(claudeAgents.Count, Is.EqualTo(7));

            Assert.That(agSkills.ContainsKey("subcore-test"), Is.True);
            Assert.That(agSkills["subcore-test"].Files["SKILL.md"], Does.StartWith("---\nname: subcore-test\n"));
            Assert.That(ccSkills["subcore-test"].Files["SKILL.md"], Does.StartWith("---\nname: subcore-test\n"));

            Assert.That(agSkills["subcore-loop"].Files["SKILL.md"], Does.Contain("disable-slash-command: true"));
            Assert.That(ccSkills["subcore-loop"].Files["SKILL.md"], Does.Contain("user-invocable: false"));

            // Lazy-loading references are preserved in named layouts and portable bundle.
            Assert.That(agSkills["subcore-harmony"].Files.ContainsKey("references/harmony3-patterns.md"), Is.True);
            Assert.That(agSkills["subcore-harmony"].Files.ContainsKey("references/transpilers-and-perf.md"), Is.True);
            Assert.That(
                portable.Files.Keys.Count(k => k.Contains("/references/", StringComparison.Ordinal)),
                Is.EqualTo(12));

            // T3 Claude agents use mcp__subcore__* without duplicate plugin-prefixed tools.
            foreach (var (fileName, content) in claudeAgents)
            {
                Assert.That(fileName, Does.StartWith("subcore-").And.EndWith(".md"));
                Assert.That(content, Does.Contain("tools: mcp__subcore__"));
                Assert.That(content, Does.Not.Contain("mcp__plugin_subcore_subcore__"));
            }

            // Token-budget discipline: managed AGENTS.md block stays well under 3,200 bytes.
            var block = $"{T3CodeBundleSync.BeginMarker}\n{PluginBundle.RulesAgentsMarkdown().TrimEnd('\n')}\n{T3CodeBundleSync.EndMarker}\n";
            Assert.That(Encoding.UTF8.GetByteCount(block), Is.LessThan(3200));
        }
    }

    [Test]
    public void Sync_delivers_all_providers_is_idempotent_and_detects_drift()
    {
        var first = T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true);

        Assert.That(first.Changed, Is.True);
        Assert.That(first.BundlePath, Is.EqualTo(_bundleRoot));
        Assert.That(File.Exists(Path.Combine(_bundleRoot, "manifest.json")), Is.True);

        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(_bundleRoot, "manifest.json")))!.AsObject();
        Assert.That(manifest["name"]?.GetValue<string>(), Is.EqualTo("subcore"));
        Assert.That(manifest["version"]?.GetValue<string>(), Is.EqualTo(SubcoreVersion.Current));
        Assert.That(manifest["skills"]!.AsArray().Count, Is.EqualTo(24));
        Assert.That(manifest["agents"]!.AsArray().Count, Is.EqualTo(7));
        Assert.That(manifest["managed_targets"]!.AsArray().Count, Is.GreaterThan(0));

        // Portable ~/.agents/skills/subcore-<skill>
        Assert.That(File.Exists(Path.Combine(_home, ".agents", "skills", "subcore-loop", "SKILL.md")), Is.True);
        Assert.That(File.Exists(Path.Combine(_home, ".agents", "skills", "subcore-harmony", "references", "harmony3-patterns.md")), Is.True);

        // T3 Antigravity ~/.gemini/config/skills/subcore-<skill> + ~/.gemini/AGENTS.md
        Assert.That(File.Exists(Path.Combine(_home, ".gemini", "config", "skills", "subcore-test", "SKILL.md")), Is.True);
        Assert.That(File.Exists(Path.Combine(_home, ".gemini", "AGENTS.md")), Is.True);

        // T3 Claude ~/.claude/skills/subcore-<skill> + ~/.claude/agents/subcore-<agent>.md
        Assert.That(File.Exists(Path.Combine(_home, ".claude", "skills", "subcore-source", "SKILL.md")), Is.True);
        Assert.That(File.Exists(Path.Combine(_home, ".claude", "agents", "subcore-navigator.md")), Is.True);

        // Codex ~/.codex/AGENTS.md
        Assert.That(File.Exists(Path.Combine(_home, ".codex", "AGENTS.md")), Is.True);

        // Second sync is 100% idempotent.
        var second = T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true);
        Assert.That(second.Changed, Is.False);

        var okCheck = T3CodeBundleSync.Check(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true);
        Assert.That(okCheck.Installed, Is.True);
        Assert.That(okCheck.UpToDate, Is.True);
        Assert.That(okCheck.Version, Is.EqualTo(SubcoreVersion.Current));
        Assert.That(okCheck.Issues, Is.Empty);

        // Drift detection: modify a skill file and bump manifest version.
        var driftedSkill = Path.Combine(_home, ".gemini", "config", "skills", "subcore-loop", "SKILL.md");
        File.WriteAllText(driftedSkill, "drifted");
        manifest["version"] = "0.0.1";
        File.WriteAllText(Path.Combine(_bundleRoot, "manifest.json"), manifest.ToJsonString());

        var driftCheck = T3CodeBundleSync.Check(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true);
        Assert.That(driftCheck.Installed, Is.True);
        Assert.That(driftCheck.UpToDate, Is.False);
        Assert.That(driftCheck.Version, Is.EqualTo("0.0.1"));
        Assert.That(driftCheck.Issues, Has.Some.Contains("version mismatch"));
        Assert.That(driftCheck.Issues, Has.Some.Contains("subcore-loop"));
    }

    [Test]
    public void Remove_preserves_user_skills_agents_and_user_authored_agents_md_sections()
    {
        var userPortableSkill = Path.Combine(_home, ".agents", "skills", "my-skill", "SKILL.md");
        var userGeminiSkill = Path.Combine(_home, ".gemini", "config", "skills", "custom-skill", "SKILL.md");
        var userClaudeAgent = Path.Combine(_home, ".claude", "agents", "custom.md");
        Directory.CreateDirectory(Path.GetDirectoryName(userPortableSkill)!);
        Directory.CreateDirectory(Path.GetDirectoryName(userGeminiSkill)!);
        Directory.CreateDirectory(Path.GetDirectoryName(userClaudeAgent)!);
        File.WriteAllText(userPortableSkill, "user portable skill");
        File.WriteAllText(userGeminiSkill, "user gemini skill");
        File.WriteAllText(userClaudeAgent, "user claude agent");

        var geminiAgentsMd = Path.Combine(_home, ".gemini", "AGENTS.md");
        var codexAgentsMd = Path.Combine(_home, ".codex", "AGENTS.md");
        Directory.CreateDirectory(Path.GetDirectoryName(codexAgentsMd)!);
        File.WriteAllText(geminiAgentsMd, "# My Gemini Rules\n\nKeep tabs as spaces.\n");
        // Leave codex AGENTS.md absent before sync so it is created with only managed block.

        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true);

        Assert.That(File.ReadAllText(geminiAgentsMd), Does.Contain("# My Gemini Rules"));
        Assert.That(File.ReadAllText(geminiAgentsMd), Does.Contain(T3CodeBundleSync.BeginMarker));

        var removed = T3CodeBundleSync.Remove(_host, _bundleRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(removed.RemovedAny, Is.True);
            Assert.That(Directory.Exists(_bundleRoot), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_home, ".agents", "skills", "subcore-loop")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_home, ".gemini", "config", "skills", "subcore-loop")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_home, ".claude", "skills", "subcore-loop")), Is.False);
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "agents", "subcore-navigator.md")), Is.False);

            // User-authored siblings remain untouched.
            Assert.That(File.ReadAllText(userPortableSkill), Is.EqualTo("user portable skill"));
            Assert.That(File.ReadAllText(userGeminiSkill), Is.EqualTo("user gemini skill"));
            Assert.That(File.ReadAllText(userClaudeAgent), Is.EqualTo("user claude agent"));

            // User-authored AGENTS.md content is preserved without managed block; empty Codex AGENTS.md is deleted.
            Assert.That(File.Exists(geminiAgentsMd), Is.True);
            Assert.That(File.ReadAllText(geminiAgentsMd), Is.EqualTo("# My Gemini Rules\n\nKeep tabs as spaces.\n"));
            Assert.That(File.Exists(codexAgentsMd), Is.False);
        }
    }

    [Test]
    public void DetectActiveT3Providers_reads_settings_provider_dirs_and_native_dirs()
    {
        var settingsPath = Path.Combine(_t3BaseDir, "userdata", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(
            settingsPath,
            """
            {
              "providerInstances": {
                "ag-1": { "driver": "antigravity" }
              }
            }
            """);
        Directory.CreateDirectory(Path.Combine(_t3BaseDir, "userdata", "providers", "claudeAgent"));
        Directory.CreateDirectory(Path.Combine(_home, ".codex"));

        var (ag, claude, codex) = T3CodeBundleSync.DetectActiveT3Providers(_host, _t3BaseDir, settingsPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ag, Is.True);
            Assert.That(claude, Is.True);
            Assert.That(codex, Is.True);
        }
    }

    [Test]
    public void End_to_end_install_doctor_and_uninstall_deconflicts_claude_and_syncs_all_t3_providers()
    {
        var sysRoot = Directory.CreateDirectory(Path.Combine(_root, "sys")).FullName;
        var sys = new SystemPaths(
            PathDirs: [Path.Combine(sysRoot, "usr", "bin")],
            ApplicationDirs: [Path.Combine(sysRoot, "usr", "share", "applications")],
            OptDir: Path.Combine(sysRoot, "opt"),
            UsrBinDir: Path.Combine(sysRoot, "usr", "bin"),
            UsrLocalBinDir: Path.Combine(sysRoot, "usr", "local", "bin"),
            UsrLibDir: Path.Combine(sysRoot, "usr", "lib"),
            UsrShareDocDir: Path.Combine(sysRoot, "usr", "share", "doc"),
            UsrShareLicensesDir: Path.Combine(sysRoot, "usr", "share", "licenses"),
            EtcDir: Path.Combine(sysRoot, "etc"));

        Directory.CreateDirectory(Path.Combine(_home, ".t3", "userdata"));
        Directory.CreateDirectory(Path.Combine(_home, ".claude"));
        Directory.CreateDirectory(Path.Combine(_home, ".gemini", "antigravity-cli"));
        Directory.CreateDirectory(Path.Combine(_home, ".codex"));
        var userRules = "# User Gemini Rules\nKeep me.\n";
        File.WriteAllText(Path.Combine(_home, ".gemini", "AGENTS.md"), userRules);

        var mcp = new McpServerCommand(Path.Combine(_root, "bin", _host.IsWindows ? "subcore-mcp.exe" : "subcore-mcp"), []);
        var config = new SubcoreConfig { McpCommand = mcp.Command };

        var firstInstall = HostInstaller.InstallAll(_host, config, mcp, sys);
        var t3Install = firstInstall.Single(h => h.Kind == HostKind.T3Code);
        var claudeInstall = firstInstall.Single(h => h.Kind == HostKind.ClaudeCode);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(t3Install.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(claudeInstall.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(claudeInstall.Detail, Does.Contain("delegated to T3 Code"));
            // No duplicate .mcp.json in Claude plugin when T3 Code manages MCP
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "skills", "subcore", ".mcp.json")), Is.False);
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "skills", "subcore", ".claude-plugin", "plugin.json")), Is.True);
            // Cross-provider skills, rules, and subagents synced
            Assert.That(File.Exists(Path.Combine(_home, ".agents", "skills", "subcore", "manifest.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(_home, ".gemini", "config", "skills", "subcore-loop", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "skills", "subcore-loop", "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "agents", "subcore-navigator.md")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(_home, ".gemini", "AGENTS.md")), Does.Contain(userRules.Trim()));
            Assert.That(File.ReadAllText(Path.Combine(_home, ".gemini", "AGENTS.md")), Does.Contain(T3CodeBundleSync.BeginMarker));
        }

        // Second install is idempotent across all hosts
        var secondInstall = HostInstaller.InstallAll(_host, config, mcp, sys);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(secondInstall.Single(h => h.Kind == HostKind.T3Code).Status, Is.EqualTo(InstallStatus.UpToDate));
            Assert.That(secondInstall.Single(h => h.Kind == HostKind.ClaudeCode).Status, Is.EqualTo(InstallStatus.UpToDate));
        }

        // Doctor reports Ok for T3 Code, Claude Code, Antigravity CLI, and Codex CLI
        var probes = new DoctorProbes(
            ProbeMcp: _ => new McpProbeResult(true, 14, "MCP server started (14 tools)"),
            RunCommand: (cmd, _) => cmd switch
            {
                "dotnet" => (true, 0, "10.0.100 [/usr/share/dotnet/sdk]\n"),
                "git" => (true, 0, "git version 2.47.0\n"),
                _ => (false, -1, string.Empty),
            },
            HasVulkanLoader: () => true,
            VulkanIcdDirs: []);

        var report = DoctorChecker.Run(_host, config, new PathOverrides(), sys, probes);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Hosts.Single(h => h.Id == "t3-code").Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(report.Hosts.Single(h => h.Id == "claude-code").Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(report.Hosts.Single(h => h.Id == "antigravity-cli").Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(report.Hosts.Single(h => h.Id == "codex-cli").Status, Is.EqualTo(CheckStatus.Ok));
        }

        // Drift in a synced skill triggers a Doctor warning
        File.WriteAllText(Path.Combine(_home, ".gemini", "config", "skills", "subcore-loop", "SKILL.md"), "drifted");
        var driftReport = DoctorChecker.Run(_host, config, new PathOverrides(), sys, probes);
        using (Assert.EnterMultipleScope())
        {
            var t3Drift = driftReport.Hosts.Single(h => h.Id == "t3-code");
            Assert.That(t3Drift.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(t3Drift.Detail, Does.Contain("skills/bundle drift"));
        }

        // Uninstall cleanly removes MCP entry and cross-provider bundle while preserving user rules
        var uninstall = HostUninstaller.UninstallAll(_host, config, purge: false, sys);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(uninstall.Single(e => e.Target == "t3-code-mcp").Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(uninstall.Single(e => e.Target == "t3-code-bundle").Status, Is.EqualTo(UninstallStatus.Removed));
            Assert.That(Directory.Exists(Path.Combine(_home, ".agents", "skills", "subcore")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_home, ".gemini", "config", "skills", "subcore-loop")), Is.False);
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "agents", "subcore-navigator.md")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(_home, ".gemini", "AGENTS.md")).Trim(), Is.EqualTo(userRules.Trim()));
        }
    }

    [Test]
    public void Remove_ignores_tampered_or_out_of_scope_manifest_targets()
    {
        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true);

        var userDir = Directory.CreateDirectory(Path.Combine(_root, "user-important-dir")).FullName;
        var userFile = Path.Combine(userDir, "keep.txt");
        File.WriteAllText(userFile, "do not delete");

        var claudeUserSkill = Path.Combine(_home, ".claude", "skills", "my-custom-skill", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(claudeUserSkill)!);
        File.WriteAllText(claudeUserSkill, "keep custom skill");

        var manifestPath = Path.Combine(_bundleRoot, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["managed_targets"] = new JsonArray(
            JsonValue.Create(userDir),
            JsonValue.Create(Path.GetDirectoryName(claudeUserSkill)!));
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        T3CodeBundleSync.Remove(_host, _bundleRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(userDir), Is.True);
            Assert.That(File.ReadAllText(userFile), Is.EqualTo("do not delete"));
            Assert.That(File.ReadAllText(claudeUserSkill), Is.EqualTo("keep custom skill"));
        }
    }

    [Test]
    [NonParallelizable]
    public void Remove_ignores_relative_manifest_targets()
    {
        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false);

        var victimDir = Path.Combine(_home, ".claude", "skills", "subcore-relative-victim");
        Directory.CreateDirectory(victimDir);
        var victimFile = Path.Combine(victimDir, "SKILL.md");
        File.WriteAllText(victimFile, "do not delete via relative path");

        var savedCwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = _home;
            var relativeVictim = Path.GetRelativePath(_home, victimDir);
            Assert.That(Path.IsPathRooted(relativeVictim), Is.False);
            Assert.That(Path.IsPathFullyQualified(relativeVictim), Is.False);

            var manifestPath = Path.Combine(_bundleRoot, "manifest.json");
            var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
            manifest["managed_targets"] = new JsonArray(JsonValue.Create(relativeVictim));
            File.WriteAllText(manifestPath, manifest.ToJsonString());

            T3CodeBundleSync.Remove(_host, _bundleRoot);
        }
        finally
        {
            Environment.CurrentDirectory = savedCwd;
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(victimDir), Is.True);
            Assert.That(File.ReadAllText(victimFile), Is.EqualTo("do not delete via relative path"));
        }
    }

    [Test]
    public void Sync_check_and_remove_preserve_crlf_line_endings_in_agents_md()
    {
        var geminiAgentsMd = Path.Combine(_home, ".gemini", "AGENTS.md");
        Directory.CreateDirectory(Path.GetDirectoryName(geminiAgentsMd)!);
        const string crlfUserRules = "# My Windows Rules\r\n\r\nKeep CRLF line endings.\r\n";
        File.WriteAllText(geminiAgentsMd, crlfUserRules);

        var first = T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: false,
            includeCodex: false);
        Assert.That(first.Changed, Is.True);

        var syncedContent = File.ReadAllText(geminiAgentsMd);
        Assert.That(syncedContent, Does.Contain("# My Windows Rules\r\n"));
        Assert.That(syncedContent, Does.Contain($"{T3CodeBundleSync.BeginMarker}\r\n"));
        Assert.That(syncedContent.Replace("\r\n", string.Empty, StringComparison.Ordinal), Does.Not.Contain("\n"));

        var second = T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: false,
            includeCodex: false);
        Assert.That(second.Changed, Is.False);

        var check = T3CodeBundleSync.Check(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: true,
            includeClaude: false,
            includeCodex: false);
        Assert.That(check.UpToDate, Is.True);
        Assert.That(check.Issues, Is.Empty);

        T3CodeBundleSync.Remove(_host, _bundleRoot);
        Assert.That(File.ReadAllText(geminiAgentsMd), Is.EqualTo(crlfUserRules));
    }

    [Test]
    public void Orphaned_begin_marker_throws_on_sync_and_reports_in_check_without_corrupting_user_text()
    {
        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: false,
            includeCodex: true);

        var codexAgentsMd = Path.Combine(_home, ".codex", "AGENTS.md");
        const string orphanedContent = $"{T3CodeBundleSync.BeginMarker}\n# User text that must survive\n";
        File.WriteAllText(codexAgentsMd, orphanedContent);

        Assert.Throws<SubcoreException>(() => T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: false,
            includeCodex: true));
        Assert.That(File.ReadAllText(codexAgentsMd), Is.EqualTo(orphanedContent));

        var check = T3CodeBundleSync.Check(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: false,
            includeCodex: true);
        Assert.That(check.UpToDate, Is.False);
        Assert.That(check.Issues, Has.Some.Contains("Malformed Subcore managed block"));

        T3CodeBundleSync.Remove(_host, _bundleRoot);
        Assert.That(File.ReadAllText(codexAgentsMd), Is.EqualTo(orphanedContent));
    }

    [Test]
    [Platform("Linux")]
    public void Remove_and_sync_do_not_traverse_symlinked_manifest_target_or_nested_symlink_directory()
    {
        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false);

        var externalDir = Directory.CreateDirectory(Path.Combine(_root, "external-important")).FullName;
        var externalFile = Path.Combine(externalDir, "secret.txt");
        File.WriteAllText(externalFile, "untouched");

        // 1. Nested directory symlink inside a managed skill directory must be unlinked without deleting external files.
        var nestedLink = Path.Combine(_home, ".claude", "skills", "subcore-loop", "extra-link");
        Directory.CreateSymbolicLink(nestedLink, externalDir);

        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(nestedLink), Is.False);
            Assert.That(File.Exists(externalFile), Is.True);
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("untouched"));
        }

        // 2. Tampered manifest pointing at a symlinked subcore-* target must not follow or remove external files.
        var symlinkTarget = Path.Combine(_home, ".claude", "skills", "subcore-symlinked");
        Directory.CreateSymbolicLink(symlinkTarget, externalDir);

        var manifestPath = Path.Combine(_bundleRoot, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["managed_targets"] = new JsonArray(JsonValue.Create(symlinkTarget));
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        T3CodeBundleSync.Remove(_host, _bundleRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(externalDir), Is.True);
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("untouched"));
            // IsAllowedManifestTarget rejected the symlinked target so it remained un-traversed.
            Assert.That(new FileInfo(symlinkTarget).LinkTarget, Is.Not.Null);
        }

        // 3. Symlinked managed root skill directory must cause Sync to refuse without touching external files.
        var symlinkedLoop = Path.Combine(_home, ".claude", "skills", "subcore-loop");
        Directory.CreateDirectory(Path.GetDirectoryName(symlinkedLoop)!);
        Directory.CreateSymbolicLink(symlinkedLoop, externalDir);

        var rootLinkEx = Assert.Throws<SubcoreException>(() => T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rootLinkEx!.Message, Does.Contain("symlink or reparse point"));
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("untouched"));
            Assert.That(File.Exists(Path.Combine(externalDir, "SKILL.md")), Is.False);
        }

        Directory.Delete(symlinkedLoop, recursive: false);

        // 4. Symlinked expected subdirectory (subcore-harmony/references) must also cause Sync to refuse.
        var symlinkedRefs = Path.Combine(_home, ".claude", "skills", "subcore-harmony", "references");
        Directory.CreateDirectory(Path.GetDirectoryName(symlinkedRefs)!);
        Directory.CreateSymbolicLink(symlinkedRefs, externalDir);

        var subDirLinkEx = Assert.Throws<SubcoreException>(() => T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(subDirLinkEx!.Message, Does.Contain("symlink or reparse point"));
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("untouched"));
            Assert.That(File.Exists(Path.Combine(externalDir, "harmony3-patterns.md")), Is.False);
        }

        Directory.Delete(symlinkedRefs, recursive: false);

        // 5. Remove with a trailing separator on a symlinked bundleRoot unlinks only the symlink, not its target.
        Directory.CreateDirectory(Path.GetDirectoryName(_bundleRoot)!);
        Directory.CreateSymbolicLink(_bundleRoot, externalDir);
        T3CodeBundleSync.Remove(_host, _bundleRoot + Path.DirectorySeparatorChar);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new FileInfo(_bundleRoot).LinkTarget, Is.Null);
            Assert.That(Directory.Exists(externalDir), Is.True);
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("untouched"));
        }
    }

    [Test]
    [Platform("Win")]
    public void Sync_preserves_files_when_existing_windows_casing_differs()
    {
        var loopDir = Directory.CreateDirectory(Path.Combine(_home, ".claude", "skills", "subcore-loop")).FullName;
        File.WriteAllText(Path.Combine(loopDir, "skill.md"), "stale lowercase skill");

        var harmonyRefsDir = Directory.CreateDirectory(Path.Combine(_home, ".claude", "skills", "subcore-harmony", "References")).FullName;
        File.WriteAllText(Path.Combine(harmonyRefsDir, "harmony3-patterns.md"), "stale");

        T3CodeBundleSync.Sync(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false);

        var check = T3CodeBundleSync.Check(
            _host,
            _bundleRoot,
            _t3BaseDir,
            includeAntigravity: false,
            includeClaude: true,
            includeCodex: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(File.Exists(Path.Combine(loopDir, "SKILL.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(_home, ".claude", "skills", "subcore-harmony", "references", "harmony3-patterns.md")), Is.True);
            Assert.That(check.UpToDate, Is.True, string.Join("; ", check.Issues));
        }
    }
}
