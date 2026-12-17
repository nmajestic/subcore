using System.Text.Json;
using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Scaffold;
using Subcore.Mcp;
using Subcore.Mcp.Prompts;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

public class McpCliParityTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-parity-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [Test]
    public async Task Mcp_docs_sync_and_docs_check_fall_back_to_config_docs_site_path_when_site_omitted()
    {
        var projectsDir = Directory.CreateDirectory(Path.Combine(_temp, "projects")).FullName;
        var siteDir = Directory.CreateDirectory(Path.Combine(_temp, "docs-site")).FullName;
        var overrideSiteDir = Directory.CreateDirectory(Path.Combine(_temp, "override-site")).FullName;
        var modDir = CreateSimpleModWithDocs(Path.Combine(projectsDir, "DocsMod"), "tester.docsmod", "Docs Mod");

        var (host, _) = CreateIsolatedHost(projectsDir, docsSitePath: siteDir);

        var verifyTool = new VerifyTool(host, new NoopSourceIndexProvider(), new NoopDefDatabaseProvider(), new PatchEngine());
        var projectTool = new ProjectTool(host);

        using var beforeCheck = JsonDocument.Parse(await verifyTool.Verify("docs_check", mod: modDir));
        var expectedTarget = Path.Combine(siteDir, "src", "content", "docs", "docs-mod");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(beforeCheck.RootElement.GetProperty("ok").GetBoolean(), Is.False, beforeCheck.RootElement.ToString());
            Assert.That(beforeCheck.RootElement.GetProperty("synced").GetBoolean(), Is.False);
            Assert.That(beforeCheck.RootElement.GetProperty("sync_target_dir").GetString(), Is.EqualTo(expectedTarget));
        }

        using var syncDoc = JsonDocument.Parse(await projectTool.Project("docs_sync", mod: modDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, syncDoc.RootElement.ToString());
            Assert.That(syncDoc.RootElement.GetProperty("synced").GetBoolean(), Is.True);
            Assert.That(syncDoc.RootElement.GetProperty("sync_target_dir").GetString(), Is.EqualTo(expectedTarget));
            Assert.That(File.Exists(Path.Combine(expectedTarget, "index.md")), Is.True);
        }

        using var afterCheck = JsonDocument.Parse(await verifyTool.Verify("docs_check", mod: modDir));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterCheck.RootElement.GetProperty("ok").GetBoolean(), Is.True, afterCheck.RootElement.ToString());
            Assert.That(afterCheck.RootElement.GetProperty("sync_target_dir").GetString(), Is.EqualTo(expectedTarget));
            Assert.That(afterCheck.RootElement.TryGetProperty("issues", out _), Is.False, afterCheck.RootElement.ToString());
        }

        // Explicit site still overrides config.DocsSitePath
        using var explicitSync = JsonDocument.Parse(await projectTool.Project("docs_sync", mod: modDir, site: overrideSiteDir));
        var expectedOverrideTarget = Path.Combine(overrideSiteDir, "src", "content", "docs", "docs-mod");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(explicitSync.RootElement.GetProperty("ok").GetBoolean(), Is.True, explicitSync.RootElement.ToString());
            Assert.That(explicitSync.RootElement.GetProperty("sync_target_dir").GetString(), Is.EqualTo(expectedOverrideTarget));
            Assert.That(File.Exists(Path.Combine(expectedOverrideTarget, "index.md")), Is.True);
        }
    }

    [Test]
    public async Task Cli_new_mcp_project_new_and_prompt_share_defaults_folder_author_package_id_and_t3()
    {
        var cliProjects = Directory.CreateDirectory(Path.Combine(_temp, "cli-projects")).FullName;
        var mcpProjects = Directory.CreateDirectory(Path.Combine(_temp, "mcp-projects")).FullName;
        var cliHome = Directory.CreateDirectory(Path.Combine(_temp, "cli-home")).FullName;

        var (cliExit, cliOutput) = Cli.Run(cliHome, "new", "Trail Rations", "--dir", cliProjects, "--t3", "--json");
        Assert.That(cliExit, Is.EqualTo(0), cliOutput);
        using var cliDoc = JsonDocument.Parse(cliOutput);

        var (host, _) = CreateIsolatedHost(mcpProjects);
        var projectTool = new ProjectTool(host);
        using var mcpDoc = JsonDocument.Parse(await projectTool.Project(
            action: "new",
            name: "Trail Rations",
            t3: true));

        var expectedAuthor = ModScaffoldRequestResolver.ResolveAuthor(null);
        var expectedPackageId = ModScaffoldGenerator.SuggestPackageId(expectedAuthor, "Trail Rations");

        var cliRoot = cliDoc.RootElement.GetProperty("mod_root").GetString()!;
        var mcpRoot = mcpDoc.RootElement.GetProperty("mod_root").GetString()!;

        var cliAbout = XDocument.Load(Path.Combine(cliRoot, "About", "About.xml")).Root!;
        var mcpAbout = XDocument.Load(Path.Combine(mcpRoot, "About", "About.xml")).Root!;

        var cliFiles = cliDoc.RootElement.GetProperty("created_files").EnumerateArray().Select(e => e.GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var mcpFiles = mcpDoc.RootElement.GetProperty("created_files").EnumerateArray().Select(e => e.GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        var prompts = new SubcorePrompts();
        var defaultPrompt = prompts.New("Trail Rations");
        var t3Prompt = prompts.New("Trail Rations", t3: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cliDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, cliOutput);
            Assert.That(mcpDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, mcpDoc.RootElement.ToString());

            Assert.That(Path.GetFileName(cliRoot), Is.EqualTo("TrailRations"));
            Assert.That(Path.GetFileName(mcpRoot), Is.EqualTo("TrailRations"));

            Assert.That(cliDoc.RootElement.GetProperty("template").GetString(), Is.EqualTo("xml"));
            Assert.That(mcpDoc.RootElement.GetProperty("template").GetString(), Is.EqualTo("xml"));

            Assert.That(cliDoc.RootElement.GetProperty("package_id").GetString(), Is.EqualTo(expectedPackageId));
            Assert.That(mcpDoc.RootElement.GetProperty("package_id").GetString(), Is.EqualTo(expectedPackageId));

            Assert.That(cliAbout.Element("author")?.Value, Is.EqualTo(expectedAuthor));
            Assert.That(mcpAbout.Element("author")?.Value, Is.EqualTo(expectedAuthor));

            Assert.That(cliFiles, Is.EqualTo(mcpFiles));
            Assert.That(File.Exists(Path.Combine(cliRoot, "t3.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(mcpRoot, "t3.json")), Is.True);

            Assert.That(defaultPrompt, Does.Contain("template=\"xml\""));
            Assert.That(defaultPrompt, Does.Not.Contain("t3=true"));
            Assert.That(t3Prompt, Does.Contain("template=\"xml\""));
            Assert.That(t3Prompt, Does.Contain("t3=true"));
        }
    }

    [Test]
    public void McpErrors_narrows_deploy_hint_to_undeployed_mod_and_leaves_unrelated_not_in_errors_untouched()
    {
        using var rangeDoc = JsonDocument.Parse(McpErrors.Fail("def", "Value is not in range."));
        using var fieldDoc = JsonDocument.Parse(McpErrors.Fail("def", "Field 'nutrition' is not in ThingDef."));
        using var notModDoc = JsonDocument.Parse(McpErrors.Fail("build", "/tmp/foo is not in a mod: no About/About.xml."));
        using var typedDoc = JsonDocument.Parse(McpErrors.Fail("launch", new ModNotDeployedException("me.mod", "/mods", "/repo"), "loop"));
        using var cliHintDoc = JsonDocument.Parse(McpErrors.Fail("launch", "me.mod is not in /mods. Run `subcore deploy /repo` first.", "loop"));
        using var alreadyMcpDoc = JsonDocument.Parse(McpErrors.Fail("launch", "me.mod is not in /mods. Run subcore_dev(action='deploy') first.", "loop"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rangeDoc.RootElement.GetProperty("error").GetString(), Is.EqualTo("Value is not in range."));
            Assert.That(fieldDoc.RootElement.GetProperty("error").GetString(), Is.EqualTo("Field 'nutrition' is not in ThingDef."));
            Assert.That(notModDoc.RootElement.GetProperty("error").GetString(), Is.EqualTo("/tmp/foo is not in a mod: no About/About.xml."));

            Assert.That(
                typedDoc.RootElement.GetProperty("error").GetString(),
                Does.Contain("Try subcore_dev(action='deploy') first."));
            Assert.That(
                cliHintDoc.RootElement.GetProperty("error").GetString(),
                Does.Contain("Try subcore_dev(action='deploy') first."));
            Assert.That(
                alreadyMcpDoc.RootElement.GetProperty("error").GetString(),
                Is.EqualTo("me.mod is not in /mods. Run subcore_dev(action='deploy') first."));
        }
    }

    [Test]
    public void Cli_root_description_and_deploy_hot_flags_are_unified_with_hidden_alias()
    {
        var cliHome = Directory.CreateDirectory(Path.Combine(_temp, "help-home")).FullName;

        var (rootExit, rootHelp) = Cli.Run(cliHome, "--help");
        var (deployExit, deployHelp) = Cli.Run(cliHome, "deploy", "--help");

        var deployCmd = DeployCommand.Create();
        var hotOneShot = deployCmd.Parse(["--hot"]);
        var hotReloadOneShot = deployCmd.Parse(["--hot-reload"]);
        var watchHot = deployCmd.Parse(["--watch", "--hot"]);
        var watchHotReload = deployCmd.Parse(["--watch", "--hot-reload"]);
        var hotNoRestart = deployCmd.Parse(["--hot", "--no-restart"]);
        var watchHotNoRestart = deployCmd.Parse(["--watch", "--hot", "--no-restart"]);
        var allHot = deployCmd.Parse(["--all", "--hot"]);
        var allHotReload = deployCmd.Parse(["--all", "--hot-reload"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rootExit, Is.EqualTo(0), rootHelp);
            Assert.That(rootHelp, Does.Contain("Development kit for RimWorld 1.7 mods."));
            Assert.That(rootHelp, Does.Not.Contain("on Linux"));

            Assert.That(deployExit, Is.EqualTo(0), deployHelp);
            Assert.That(deployHelp, Does.Contain("--hot"));
            Assert.That(deployHelp, Does.Not.Contain("--hot-reload"));

            Assert.That(hotOneShot.Errors, Is.Empty);
            Assert.That(hotReloadOneShot.Errors, Is.Empty);
            Assert.That(watchHot.Errors, Is.Empty);
            Assert.That(watchHotReload.Errors, Is.Empty);
            Assert.That(hotNoRestart.Errors, Is.Empty);

            Assert.That(watchHotNoRestart.Errors, Is.Not.Empty);
            Assert.That(allHot.Errors, Is.Not.Empty);
            Assert.That(allHotReload.Errors, Is.Not.Empty);
        }
    }

    private (HostEnvironment Host, string ConfigPath) CreateIsolatedHost(string projectsDir, string? docsSitePath = null)
    {
        var home = Directory.CreateDirectory(Path.Combine(_temp, $"home-{Guid.NewGuid():N}")).FullName;
        var configHome = Directory.CreateDirectory(Path.Combine(home, "config")).FullName;
        var cacheHome = Directory.CreateDirectory(Path.Combine(home, "cache")).FullName;

        var vars = new Dictionary<string, string>
        {
            ["XDG_CONFIG_HOME"] = configHome,
            ["XDG_CACHE_HOME"] = cacheHome,
            ["APPDATA"] = configHome,
            ["LOCALAPPDATA"] = cacheHome,
        };
        var host = new HostEnvironment(home, name => vars.GetValueOrDefault(name));
        var configPath = SubcoreConfig.FilePath(host);
        var config = new SubcoreConfig
        {
            ProjectsDir = projectsDir,
            DocsSitePath = docsSitePath,
        };
        config.Save(configPath);
        return (host, configPath);
    }

    private static string CreateSimpleModWithDocs(string modDir, string packageId, string name)
    {
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        Directory.CreateDirectory(Path.Combine(modDir, "docs"));
        File.WriteAllText(
            Path.Combine(modDir, "About", "About.xml"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <author>Tester</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Test mod.</description>
            </ModMetaData>
            """);
        File.WriteAllText(
            Path.Combine(modDir, "docs", "index.md"),
            """
            ---
            title: Docs Mod
            description: Test docs page.
            ---

            ## Overview

            Test documentation body.
            """);
        return modDir;
    }

    private sealed class NoopSourceIndexProvider : ISourceIndexProvider
    {
        public bool IsBuildIndexed(string? buildKey = null) => false;

        public SourceIndexHandle EnsureReady(string? buildKey = null, bool includeMods = false, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoopDefDatabaseProvider : IDefDatabaseProvider
    {
        public DefDatabaseHandle EnsureReady(string? buildKey = null, bool includeMods = true, IReadOnlyList<string>? extraModPaths = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
