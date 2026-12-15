using System.CommandLine;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

[NonParallelizable]
[SupportedOSPlatform("linux")]
public class AgentsFileGeneratorTests
{
    private string _temp = null!;
    private string? _origConfigHome;
    private string? _origCacheHome;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-agents-test-").FullName;
        _origConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        _origCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

        var home = Path.Combine(_temp, "home");
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", home);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _origConfigHome);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _origCacheHome);
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void Generates_tailored_xml_only_agents_under_byte_budget(AgentsToolMode mode)
    {
        var modDir = CreateMod("XmlMod", "author.xmlmod", "XML Content Mod", ModTemplateKind.Xml, withScenarios: true);

        var result = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode));
        Assert.That(result.Ok, Is.True, result.Error);

        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        var bytes = Encoding.UTF8.GetByteCount(content);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes), $"XML ({mode}) exceeded budget: {bytes} B");
            Assert.That(result.Kind, Is.EqualTo("xml"));
            Assert.That(content, Does.StartWith(AgentsFileGenerator.StartMarker + "\n"));
            Assert.That(content, Does.Contain(AgentsFileGenerator.EndMarker));
            Assert.That(content, Does.Contain("author.xmlmod"));
            Assert.That(content, Does.Contain("Orient"));
            Assert.That(content, Does.Contain("Implement"));
            Assert.That(content, Does.Contain("Pre-Launch Gate"));
            Assert.That(content, Does.Contain("Live Verify / Hot Reload"));
            Assert.That(content, Does.Contain("Specialist Subagents"));
            Assert.That(content, Does.Contain("Scenarios/"));
            // XML-only omits C#, Harmony, and build rules
            Assert.That(content, Does.Not.Contain("subcore_src"));
            Assert.That(content, Does.Not.Contain("subcore src"));
            Assert.That(content, Does.Not.Contain("subcore_harmony"));
            Assert.That(content, Does.Not.Contain("subcore harmony"));
            Assert.That(content, Does.Not.Contain("0Harmony"));
            Assert.That(content, Does.Not.Contain("subcore build"));
            Assert.That(content, Does.Not.Contain("action=\"build\""));
        }
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void Generates_tailored_csharp_agents_under_byte_budget(AgentsToolMode mode)
    {
        var modDir = CreateMod("CSharpMod", "author.csmod", "CSharp Mechanics Mod", ModTemplateKind.CSharp, withTests: true);

        var result = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode));
        Assert.That(result.Ok, Is.True, result.Error);

        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        var bytes = Encoding.UTF8.GetByteCount(content);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes), $"C# ({mode}) exceeded budget: {bytes} B");
            Assert.That(result.Kind, Is.EqualTo("csharp"));
            Assert.That(content, Does.Contain("author.csmod"));
            Assert.That(content, Does.Contain("outline first"));
            Assert.That(content, Does.Contain("source"));
            Assert.That(content, Does.Contain("build"));
            Assert.That(content, Does.Contain("navigator"));
            if (mode is AgentsToolMode.Mcp or AgentsToolMode.Both)
                Assert.That(content, Does.Contain("subcore_src"));
            if (mode is AgentsToolMode.Cli or AgentsToolMode.Both)
                Assert.That(content, Does.Contain("subcore src"));
            // Non-Harmony C# mod omits Harmony rules
            Assert.That(content, Does.Not.Contain("subcore_harmony"));
            Assert.That(content, Does.Not.Contain("subcore harmony"));
            Assert.That(content, Does.Not.Contain("0Harmony"));
            Assert.That(content, Does.Not.Contain("reviewer"));
        }
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void Generates_tailored_harmony_agents_under_byte_budget(AgentsToolMode mode)
    {
        var modDir = CreateMod("HarmonyMod", "author.harmonymod", "Harmony Patch Mod", ModTemplateKind.Harmony, withScenarios: true, withTests: true);

        var result = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode));
        Assert.That(result.Ok, Is.True, result.Error);

        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        var bytes = Encoding.UTF8.GetByteCount(content);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes), $"Harmony ({mode}) exceeded budget: {bytes} B");
            Assert.That(result.Kind, Is.EqualTo("harmony"));
            Assert.That(content, Does.Contain("author.harmonymod"));
            Assert.That(content, Does.Contain("brrainz.harmony"));
            Assert.That(content, Does.Contain("0Harmony.dll"));
            Assert.That(content, Does.Contain("outline first"));
            Assert.That(content, Does.Contain("navigator"));
            Assert.That(content, Does.Contain("reviewer"));
            if (mode is AgentsToolMode.Mcp or AgentsToolMode.Both)
            {
                Assert.That(content, Does.Contain("subcore_src"));
                Assert.That(content, Does.Contain("subcore_harmony"));
                Assert.That(content, Does.Contain("il"));
                Assert.That(content, Does.Contain("patch_new"));
                Assert.That(content, Does.Contain("patch_check"));
                Assert.That(content, Does.Contain("conflicts"));
            }

            if (mode is AgentsToolMode.Cli or AgentsToolMode.Both)
            {
                Assert.That(content, Does.Contain("subcore harmony il"));
                Assert.That(content, Does.Contain("subcore harmony patch-new"));
            }
        }
    }

    [Test]
    public void Detects_harmony_via_direct_0harmony_reference_without_about_dependency()
    {
        var modDir = CreateMod("DirectHarmony", "author.directharmony", "Direct Harmony Mod", ModTemplateKind.CSharp);
        var csprojPath = Path.Combine(modDir, "Source", "DirectHarmony", "DirectHarmony.csproj");
        File.WriteAllText(csprojPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <AssemblyName>DirectHarmony</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="0Harmony" HintPath="$(HarmonyDir)/1.7/Assemblies/0Harmony.dll" Private="false" />
              </ItemGroup>
            </Project>
            """);

        var profile = AgentsFileGenerator.InspectMod(modDir);
        Assert.That(profile.Kind, Is.EqualTo(ModTemplateKind.Harmony));
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void Generates_workspace_agents_referencing_multi_mod_commands_under_byte_budget(AgentsToolMode mode)
    {
        var projectsDir = Path.Combine(_temp, $"ws-{mode}");
        Directory.CreateDirectory(projectsDir);

        CreateModIn(projectsDir, "AlphaXml", "author.alpha", "Alpha XML", ModTemplateKind.Xml);
        CreateModIn(projectsDir, "BetaCode", "author.beta", "Beta Code", ModTemplateKind.CSharp);
        CreateModIn(projectsDir, "GammaHarmony", "author.gamma", "Gamma Harmony", ModTemplateKind.Harmony);
        // Add extra mods to verify large workspaces stay under 3,200 B.
        for (var i = 0; i < 12; i++)
            CreateModIn(projectsDir, $"ZetaExtra{i:D2}", $"author.zeta{i:D2}", $"Zeta Extra {i:D2}", ModTemplateKind.Xml);

        var result = AgentsFileGenerator.Init(new AgentsRequest(projectsDir, Mode: mode, Workspace: true));
        Assert.That(result.Ok, Is.True, result.Error);

        var content = File.ReadAllText(Path.Combine(projectsDir, "AGENTS.md"));
        var bytes = Encoding.UTF8.GetByteCount(content);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes), $"Workspace ({mode}) exceeded budget: {bytes} B");
            Assert.That(result.Workspace, Is.True);
            Assert.That(content, Does.Contain("deploy --all"));
            Assert.That(content, Does.Contain("diff impact --all"));
            Assert.That(content, Does.Contain("docs --all"));
            Assert.That(content, Does.Contain("AlphaXml/"));
            Assert.That(content, Does.Contain("BetaCode/"));
            Assert.That(content, Does.Contain("GammaHarmony/"));
            Assert.That(content, Does.Contain("+5 more mods"));
        }
    }

    [Test]
    public void Preserves_user_notes_on_init_without_markers_and_sync_with_markers()
    {
        var modDir = CreateMod("MergeMod", "author.mergemod", "Merge Mod", ModTemplateKind.Xml);
        var agentsPath = Path.Combine(modDir, "AGENTS.md");

        // Pre-existing user notes without markers.
        const string userNotes = "## My Custom Mod Notes\n\n- Always keep steel recipes balanced.\n";
        File.WriteAllText(agentsPath, userNotes);

        var initResult = AgentsFileGenerator.Init(new AgentsRequest(modDir));
        Assert.That(initResult.Ok, Is.True, initResult.Error);
        var afterInit = File.ReadAllText(agentsPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterInit, Does.Contain(AgentsFileGenerator.StartMarker));
            Assert.That(afterInit, Does.Contain(AgentsFileGenerator.EndMarker));
            Assert.That(afterInit, Does.Contain("Always keep steel recipes balanced."));
        }

        // Add custom notes both ABOVE and BELOW managed markers, then upgrade mod to C# and sync.
        const string topBanner = "<!-- custom top note -->\n# Team Policy\n\nKeep PRs small.\n\n";
        File.WriteAllText(agentsPath, topBanner + afterInit);

        // Add a C# project so the managed block changes.
        var csprojDir = Path.Combine(modDir, "Source", "MergeMod");
        Directory.CreateDirectory(csprojDir);
        File.WriteAllText(Path.Combine(csprojDir, "MergeMod.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>MergeMod</AssemblyName></PropertyGroup></Project>");

        var checkDrifted = AgentsFileGenerator.Check(new AgentsRequest(modDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(checkDrifted.Ok, Is.False);
            Assert.That(checkDrifted.Status, Is.EqualTo(AgentsCheckStatus.Drifted));
            Assert.That(checkDrifted.Reasons, Is.Not.Empty);
            Assert.That(checkDrifted.DiffSummary, Is.Not.Null.And.Not.Empty);
        }

        var syncResult = AgentsFileGenerator.Sync(new AgentsRequest(modDir));
        Assert.That(syncResult.Ok, Is.True, syncResult.Error);
        Assert.That(syncResult.Changed, Is.True);

        var afterSync = File.ReadAllText(agentsPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterSync, Does.StartWith(topBanner));
            Assert.That(afterSync, Does.Contain("Always keep steel recipes balanced."));
            Assert.That(afterSync, Does.Contain("subcore_src"));
        }

        var checkClean = AgentsFileGenerator.Check(new AgentsRequest(modDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(checkClean.Ok, Is.True);
            Assert.That(checkClean.Status, Is.EqualTo(AgentsCheckStatus.UpToDate));
            Assert.That(checkClean.Reasons, Is.Empty);
        }

        // Overwrite replaces everything cleanly.
        var overwriteResult = AgentsFileGenerator.Init(new AgentsRequest(modDir, Overwrite: true));
        Assert.That(overwriteResult.Ok, Is.True);
        var afterOverwrite = File.ReadAllText(agentsPath);
        Assert.That(afterOverwrite, Does.Not.Contain("Keep PRs small."));
        Assert.That(afterOverwrite, Does.Not.Contain("Always keep steel recipes balanced."));
    }

    [Test]
    public void Manages_claude_gemini_cursor_shims_and_never_clobbers_custom_claude_md()
    {
        var modDir = CreateMod("ShimsMod", "author.shimsmod", "Shims Mod", ModTemplateKind.Xml);
        var claudePath = Path.Combine(modDir, "CLAUDE.md");
        const string customClaude = "# Custom Claude Instructions\nDo not delete me.\n";
        File.WriteAllText(claudePath, customClaude);

        var shims = new[] { AgentsHostShim.Claude, AgentsHostShim.Gemini, AgentsHostShim.Cursor };
        var init = AgentsFileGenerator.Init(new AgentsRequest(modDir, Shims: shims));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(init.Ok, Is.True, init.Error);
            Assert.That(File.ReadAllText(claudePath), Is.EqualTo(customClaude));
            Assert.That(init.Shims.Single(s => s.Shim == AgentsHostShim.Claude).Status, Is.EqualTo(AgentsShimStatus.CustomPreserved));
            Assert.That(init.Warnings, Has.Some.Contains("CLAUDE.md"));
            Assert.That(File.ReadAllText(Path.Combine(modDir, "GEMINI.md")), Is.EqualTo("@AGENTS.md\n"));
            var cursorContent = File.ReadAllText(Path.Combine(modDir, ".cursor", "rules", "subcore.mdc"));
            Assert.That(cursorContent, Does.Contain("AGENTS.md"));
            Assert.That(cursorContent, Does.Contain("alwaysApply: true"));
        }

        // Overwrite explicitly replaces custom CLAUDE.md.
        var overwrite = AgentsFileGenerator.Init(new AgentsRequest(modDir, Shims: shims, Overwrite: true));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(overwrite.Ok, Is.True);
            Assert.That(File.ReadAllText(claudePath), Is.EqualTo("@AGENTS.md\n"));
            Assert.That(overwrite.Shims.Single(s => s.Shim == AgentsHostShim.Claude).Status, Is.EqualTo(AgentsShimStatus.Updated));
        }

        // Deleting GEMINI.md causes check to report drifted.
        File.Delete(Path.Combine(modDir, "GEMINI.md"));
        var check = AgentsFileGenerator.Check(new AgentsRequest(modDir, Shims: shims));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Status, Is.EqualTo(AgentsCheckStatus.Drifted));
            Assert.That(check.Shims.Single(s => s.Shim == AgentsHostShim.Gemini).Status, Is.EqualTo(AgentsShimStatus.Missing));
        }
    }

    [Test]
    public void Check_reports_missing_when_agents_md_does_not_exist()
    {
        var modDir = CreateMod("MissingMod", "author.missing", "Missing Mod", ModTemplateKind.Xml);

        var check = AgentsFileGenerator.Check(new AgentsRequest(modDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Status, Is.EqualTo(AgentsCheckStatus.Missing));
            Assert.That(check.Reasons, Has.Some.Contains("missing").IgnoreCase);
        }
    }

    [Test]
    public void Cli_agents_init_sync_check_and_all_work_with_json_output()
    {
        var projectsDir = Path.Combine(_temp, "cli-projects");
        Directory.CreateDirectory(projectsDir);
        var modA = CreateModIn(projectsDir, "CliModA", "author.clia", "CLI Mod A", ModTemplateKind.Xml);
        var modB = CreateModIn(projectsDir, "CliModB", "author.clib", "CLI Mod B", ModTemplateKind.Harmony);

        // check before init exits non-zero with status=missing.
        var preCheck = InvokeCli("agents", "check", modA, "--json");
        Assert.That(preCheck.ExitCode, Is.Not.EqualTo(0));
        var preJson = JsonDocument.Parse(preCheck.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(preJson.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(preJson.GetProperty("status").GetString(), Is.EqualTo("missing"));
        }

        // init creates AGENTS.md + claude & gemini shims.
        var initRes = InvokeCli("agents", "init", modA, "--mode", "both", "--shims", "claude,gemini", "--json");
        Assert.That(initRes.ExitCode, Is.EqualTo(0), initRes.StdOut + initRes.StdErr);
        var initJson = JsonDocument.Parse(initRes.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(initJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(initJson.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(initJson.GetProperty("mode").GetString(), Is.EqualTo("both"));
            Assert.That(initJson.GetProperty("managed_byte_count").GetInt32(), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(File.Exists(Path.Combine(modA, "CLAUDE.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(modA, "GEMINI.md")), Is.True);
        }

        // check now passes.
        var okCheck = InvokeCli("agents", "check", modA, "--mode", "both", "--shims", "claude,gemini", "--json");
        Assert.That(okCheck.ExitCode, Is.EqualTo(0), okCheck.StdOut + okCheck.StdErr);
        var okJson = JsonDocument.Parse(okCheck.StdOut).RootElement;
        Assert.That(okJson.GetProperty("status").GetString(), Is.EqualTo("up_to_date"));

        // Corrupt managed block -> check exits non-zero with status=drifted.
        var agentsPath = Path.Combine(modA, "AGENTS.md");
        File.WriteAllText(agentsPath, File.ReadAllText(agentsPath).Replace("CLI Mod A", "Stale Name") + "\n## User Section\nKeep this.\n");
        var driftCheck = InvokeCli("agents", "check", modA, "--mode", "both", "--shims", "claude,gemini", "--json");
        Assert.That(driftCheck.ExitCode, Is.Not.EqualTo(0));
        var driftJson = JsonDocument.Parse(driftCheck.StdOut).RootElement;
        Assert.That(driftJson.GetProperty("status").GetString(), Is.EqualTo("drifted"));

        // sync repairs drift and preserves user section.
        var syncRes = InvokeCli("agents", "sync", modA, "--mode", "both", "--shims", "claude,gemini", "--json");
        Assert.That(syncRes.ExitCode, Is.EqualTo(0), syncRes.StdOut + syncRes.StdErr);
        Assert.That(File.ReadAllText(agentsPath), Does.Contain("CLI Mod A"));
        Assert.That(File.ReadAllText(agentsPath), Does.Contain("Keep this."));

        // --all --workspace syncs every mod and workspace root.
        var syncAll = InvokeCli("agents", "sync", "--all", "--workspace", "--projects-dir", projectsDir, "--json");
        Assert.That(syncAll.ExitCode, Is.EqualTo(0), syncAll.StdOut + syncAll.StdErr);
        var syncAllJson = JsonDocument.Parse(syncAll.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncAllJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(syncAllJson.GetProperty("mods_processed").GetInt32(), Is.EqualTo(2));
            Assert.That(syncAllJson.GetProperty("mods_failed").GetInt32(), Is.EqualTo(0));
            Assert.That(File.Exists(Path.Combine(projectsDir, "AGENTS.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(modB, "AGENTS.md")), Is.True);
        }

        var checkAll = InvokeCli("agents", "check", "--all", "--workspace", "--projects-dir", projectsDir, "--json");
        Assert.That(checkAll.ExitCode, Is.EqualTo(0), checkAll.StdOut + checkAll.StdErr);
    }

    [Test]
    public async Task Mcp_project_tool_agents_sync_and_check_work_end_to_end()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(game.Temp, "projects")).FullName;
        var modDir = CreateModIn(projectsDir, "McpHarmony", "author.mcpharmony", "MCP Harmony Mod", ModTemplateKind.Harmony);

        await using var client = await ConnectMcpAsync(game, modsDir, projectsDir);

        // Initial check -> missing.
        var initialCheck = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "agents_check",
            ["mod"] = modDir,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialCheck.GetProperty("ok").GetBoolean(), Is.False, initialCheck.ToString());
            Assert.That(initialCheck.GetProperty("status").GetString(), Is.EqualTo("missing"));
        }

        // Sync single mod via subcore_project(action="agents_sync").
        var synced = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "agents_sync",
            ["mod"] = modDir,
            ["mode"] = "mcp",
            ["shims"] = "claude,cursor",
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(synced.GetProperty("ok").GetBoolean(), Is.True, synced.ToString());
            Assert.That(synced.GetProperty("action").GetString(), Is.EqualTo("agents_sync"));
            Assert.That(synced.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(synced.GetProperty("kind").GetString(), Is.EqualTo("harmony"));
            Assert.That(synced.GetProperty("managed_byte_count").GetInt32(), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(File.Exists(Path.Combine(modDir, "AGENTS.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(modDir, "CLAUDE.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(modDir, ".cursor", "rules", "subcore.mdc")), Is.True);
        }

        // Check via dry_run=true -> up_to_date.
        var cleanCheck = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "agents_sync",
            ["mod"] = modDir,
            ["shims"] = "claude,cursor",
            ["dry_run"] = true,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cleanCheck.GetProperty("ok").GetBoolean(), Is.True, cleanCheck.ToString());
            Assert.That(cleanCheck.GetProperty("status").GetString(), Is.EqualTo("up_to_date"));
        }

        // Sync workspace + all mods via MCP.
        var wsSync = await CallJsonAsync(client, "subcore_project", new Dictionary<string, object?>
        {
            ["action"] = "agents_sync",
            ["all"] = true,
            ["workspace"] = true,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(wsSync.GetProperty("ok").GetBoolean(), Is.True, wsSync.ToString());
            Assert.That(wsSync.GetProperty("mods_processed").GetInt32(), Is.EqualTo(1));
            Assert.That(File.Exists(Path.Combine(projectsDir, "AGENTS.md")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(projectsDir, "AGENTS.md")), Does.Contain("deploy --all"));
        }
    }

    [Test]
    public void Duplicate_managed_markers_are_rejected_by_check_and_sync()
    {
        var modDir = CreateMod("DupMarkers", "author.dupmarkers", "Dup Markers Mod", ModTemplateKind.Xml);
        var agentsPath = Path.Combine(modDir, "AGENTS.md");
        File.WriteAllText(agentsPath, $"""
            {AgentsFileGenerator.StartMarker}
            First block
            {AgentsFileGenerator.EndMarker}

            {AgentsFileGenerator.StartMarker}
            Second block
            {AgentsFileGenerator.EndMarker}
            """);

        var check = AgentsFileGenerator.Check(new AgentsRequest(modDir, Shims: []));
        var sync = AgentsFileGenerator.Sync(new AgentsRequest(modDir, Shims: []));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Status, Is.EqualTo(AgentsCheckStatus.Drifted));
            Assert.That(check.Reasons, Has.Some.Contains("duplicate").IgnoreCase);

            Assert.That(sync.Ok, Is.False);
            Assert.That(sync.Error, Does.Contain("duplicate").IgnoreCase);
        }
    }

    private string CreateMod(
        string folderName,
        string packageId,
        string name,
        ModTemplateKind kind,
        bool withScenarios = false,
        bool withTests = false) =>
        CreateModIn(_temp, folderName, packageId, name, kind, withScenarios, withTests);

    private static string CreateModIn(
        string parentDir,
        string folderName,
        string packageId,
        string name,
        ModTemplateKind kind,
        bool withScenarios = false,
        bool withTests = false)
    {
        var modDir = Path.Combine(parentDir, folderName);
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Defs"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Patches"));
        Directory.CreateDirectory(Path.Combine(modDir, "docs"));

        var depsXml = kind == ModTemplateKind.Harmony
            ? """
                <modDependencies>
                  <li>
                    <packageId>brrainz.harmony</packageId>
                    <displayName>Harmony</displayName>
                  </li>
                </modDependencies>
              """
            : string.Empty;

        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <author>TestAuthor</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Test mod.</description>
            {depsXml}
            </ModMetaData>
            """);

        File.WriteAllText(Path.Combine(modDir, "LoadFolders.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.7>
                <li>/</li>
                <li>1.7</li>
              </v1.7>
            </loadFolders>
            """);

        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """{ "docs_slug": "test-mod", "test_profile": "default" }""" + "\n");

        if (kind is ModTemplateKind.CSharp or ModTemplateKind.Harmony)
        {
            var sourceDir = Path.Combine(modDir, "Source", folderName);
            Directory.CreateDirectory(sourceDir);
            var harmonyPkg = kind == ModTemplateKind.Harmony
                ? """<PackageReference Include="Lib.Harmony.Ref" Version="3.0.0-rc.11" PrivateAssets="all" />"""
                : string.Empty;
            File.WriteAllText(Path.Combine(sourceDir, $"{folderName}.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <AssemblyName>{folderName}</AssemblyName>
                    <OutputPath>../../1.7/Assemblies/</OutputPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Krafs.Rimworld.Ref" Version="1.7.5028" ExcludeAssets="runtime" />
                    {harmonyPkg}
                  </ItemGroup>
                </Project>
                """);
        }

        if (withScenarios)
        {
            Directory.CreateDirectory(Path.Combine(modDir, "Scenarios"));
            File.WriteAllText(Path.Combine(modDir, "Scenarios", "smoke.yaml"), "name: smoke\n");
        }

        if (withTests)
        {
            var testsDir = Path.Combine(modDir, "Tests", $"{folderName}.Tests");
            Directory.CreateDirectory(testsDir);
            File.WriteAllText(Path.Combine(testsDir, $"{folderName}.Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        }

        return modDir;
    }

    private static (int ExitCode, string StdOut, string StdErr) InvokeCli(params string[] args)
    {
        var root = new RootCommand("Test root");
        var globalOptions = typeof(AgentsCommand).Assembly.GetType("Subcore.Cli.GlobalOptions")
            ?? throw new InvalidOperationException("Could not locate Subcore.Cli.GlobalOptions.");
        globalOptions.GetMethod("AddTo")!.Invoke(null, [root]);
        root.Subcommands.Add(AgentsCommand.Create());

        var origOut = Console.Out;
        var origErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errWriter);

        try
        {
            var parseResult = root.Parse(args);
            try
            {
                var exitCode = parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
                return (exitCode, outWriter.ToString(), errWriter.ToString());
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                var errJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
                return (1, outWriter.GetStringBuilder().Length > 0 ? outWriter.ToString() : errJson, errWriter.ToString());
            }
        }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
    }

    private static async Task<JsonElement> CallJsonAsync(
        McpClient client,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(toolName, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static Task<McpClient> ConnectMcpAsync(FakeGame game, string modsDir, string projectsDir)
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-agents-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = game.Temp,
                ["XDG_CONFIG_HOME"] = Path.Combine(game.Temp, "config"),
                ["XDG_CACHE_HOME"] = game.Temp,
                ["XDG_RUNTIME_DIR"] = game.Temp,
                ["SUBCORE_GAME_DIR"] = game.Folder,
                ["SUBCORE_MODS_DIR"] = modsDir,
                ["SUBCORE_PROJECTS_DIR"] = projectsDir,
            },
        });
        return McpClient.CreateAsync(transport);
    }
}
