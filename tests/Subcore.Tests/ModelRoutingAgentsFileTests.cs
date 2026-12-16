using System.CommandLine;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

[NonParallelizable]
public class ModelRoutingAgentsFileTests
{
    private static readonly string[] AllElevenRoles =
    [
        "architect",
        "implementer",
        "designer",
        "artist",
        "navigator",
        "researcher",
        "reviewer",
        "triager",
        "runner",
        "migrator",
        "publisher",
    ];

    private string _temp = null!;
    private string? _origConfigHome;
    private string? _origCacheHome;
    private string? _origAppData;
    private string? _origLocalAppData;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-model-routing-agents-").FullName;
        _origConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        _origCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        _origAppData = Environment.GetEnvironmentVariable("APPDATA");
        _origLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");

        var configHome = Path.Combine(_temp, "home");
        Directory.CreateDirectory(configHome);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", configHome);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", configHome);
        Environment.SetEnvironmentVariable("APPDATA", configHome);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", configHome);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _origConfigHome);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _origCacheHome);
        Environment.SetEnvironmentVariable("APPDATA", _origAppData);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", _origLocalAppData);
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [TestCase(ModTemplateKind.Xml, AgentsToolMode.Mcp)]
    [TestCase(ModTemplateKind.Xml, AgentsToolMode.Cli)]
    [TestCase(ModTemplateKind.Xml, AgentsToolMode.Both)]
    [TestCase(ModTemplateKind.CSharp, AgentsToolMode.Mcp)]
    [TestCase(ModTemplateKind.CSharp, AgentsToolMode.Cli)]
    [TestCase(ModTemplateKind.CSharp, AgentsToolMode.Both)]
    [TestCase(ModTemplateKind.Harmony, AgentsToolMode.Mcp)]
    [TestCase(ModTemplateKind.Harmony, AgentsToolMode.Cli)]
    [TestCase(ModTemplateKind.Harmony, AgentsToolMode.Both)]
    public void Mod_agents_lists_all_11_roles_and_zero_routing_overhead_when_disabled(
        ModTemplateKind kind,
        AgentsToolMode mode)
    {
        var modDir = CreateMod($"Mod-{kind}-{mode}", $"author.mod.{kind}.{mode}".ToLowerInvariant(), $"Mod {kind}", kind);

        var defaultResult = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode, GlobalModels: null));
        Assert.That(defaultResult.Ok, Is.True, defaultResult.Error);

        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(defaultResult.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(Encoding.UTF8.GetByteCount(content), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            foreach (var role in AllElevenRoles)
                Assert.That(content, Does.Contain($"`{role}`"), $"Missing role '{role}' in {kind}/{mode}");
            Assert.That(content, Does.Contain("`architect` (read-only"));
            Assert.That(content, Does.Not.Contain("## Model Routing"));
            Assert.That(content, Does.Not.Contain("Model routing:"));
        }

        var disabledModels = new ModelsConfig
        {
            Enabled = false,
            Roles = new Dictionary<string, RoleBindingConfig>
            {
                ["implementer"] = new() { Provider = "openai", Model = "gpt-5.4" },
            },
        };
        var disabledCheck = AgentsFileGenerator.Check(new AgentsRequest(modDir, Mode: mode, GlobalModels: disabledModels));
        Assert.That(disabledCheck.Ok, Is.True, "Disabled models config must produce identical AGENTS.md.");
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void Workspace_agents_lists_all_11_roles_and_respects_budget_and_routing_toggle(AgentsToolMode mode)
    {
        var wsDir = Path.Combine(_temp, $"ws-{mode}");
        Directory.CreateDirectory(wsDir);
        CreateModIn(wsDir, "AlphaXml", "author.alpha", "Alpha XML", ModTemplateKind.Xml);
        CreateModIn(wsDir, "BetaHarmony", "author.beta", "Beta Harmony", ModTemplateKind.Harmony);

        var offResult = AgentsFileGenerator.Init(new AgentsRequest(wsDir, Mode: mode, Workspace: true, GlobalModels: null));
        Assert.That(offResult.Ok, Is.True, offResult.Error);
        var offContent = File.ReadAllText(Path.Combine(wsDir, "AGENTS.md"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(offResult.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            foreach (var role in AllElevenRoles)
                Assert.That(offContent, Does.Contain($"`{role}`"), $"Missing role '{role}' in workspace/{mode}");
            Assert.That(offContent, Does.Contain("`architect` (read-only"));
            Assert.That(offContent, Does.Not.Contain("Model routing:"));
        }

        var onModels = new ModelsConfig { Enabled = true };
        var onResult = AgentsFileGenerator.Sync(new AgentsRequest(wsDir, Mode: mode, Workspace: true, GlobalModels: onModels));
        Assert.That(onResult.Ok, Is.True, onResult.Error);
        var onContent = File.ReadAllText(Path.Combine(wsDir, "AGENTS.md"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(onResult.Changed, Is.True);
            Assert.That(onResult.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(onContent, Does.Contain("Model routing: enabled via global config"));
            Assert.That(onContent, Does.Contain("`architect` strictly read-only"));
        }
    }

    [Test]
    public void Mod_overrides_with_global_aliases_render_compactly_and_detect_drift_via_cli()
    {
        var modDir = CreateMod("RoutingMod", "author.routingmod", "Routing Mod", ModTemplateKind.Harmony);
        var subcoreJsonPath = Path.Combine(modDir, "subcore.json");

        var globalConfigPath = SubcoreConfig.FilePath(HostEnvironment.Current);
        Directory.CreateDirectory(Path.GetDirectoryName(globalConfigPath)!);
        File.WriteAllText(globalConfigPath, """
            {
              "models": {
                "enabled": true,
                "aliases": {
                  "opus": { "provider": "anthropic", "model": "claude-opus-4-6", "tier": "deep", "effort": "high" },
                  "mini": { "provider": "openai", "model": "gpt-5-mini", "tier": "fast" }
                }
              }
            }
            """);

        File.WriteAllText(subcoreJsonPath, """
            {
              "docs_slug": "routing-mod",
              "test_profile": "default",
              "models": {
                "roles": {
                  "architect": { "use": "opus" },
                  "implementer": { "provider": "openai", "model": "gpt-5.4", "effort": "medium", "fallback": { "use": "mini" } }
                }
              }
            }
            """);

        var sync1 = InvokeCli("agents", "sync", modDir, "--json");
        Assert.That(sync1.ExitCode, Is.EqualTo(0), sync1.StdOut + sync1.StdErr);
        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Encoding.UTF8.GetByteCount(content), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(content, Does.Contain("## Model Routing"));
            Assert.That(content, Does.Contain("`architect[ro]=anthropic/claude-opus-4-6|deep(high)`"));
            Assert.That(content, Does.Contain("`implementer=openai/gpt-5.4(medium), fb=openai/gpt-5-mini|fast`"));
        }

        // Sync is idempotent.
        var sync2 = InvokeCli("agents", "sync", modDir, "--json");
        Assert.That(sync2.ExitCode, Is.EqualTo(0), sync2.StdOut + sync2.StdErr);
        var sync2Json = JsonDocument.Parse(sync2.StdOut).RootElement;
        Assert.That(sync2Json.GetProperty("changed").GetBoolean(), Is.False);

        var checkClean = InvokeCli("agents", "check", modDir, "--json");
        Assert.That(checkClean.ExitCode, Is.EqualTo(0), checkClean.StdOut + checkClean.StdErr);

        // Mutating subcore.json models triggers drift detection.
        File.WriteAllText(subcoreJsonPath, """
            {
              "docs_slug": "routing-mod",
              "test_profile": "default",
              "models": {
                "roles": {
                  "architect": { "use": "opus" },
                  "implementer": { "provider": "openai", "model": "gpt-5.4", "effort": "high", "fallback": { "use": "mini" } }
                }
              }
            }
            """);

        var checkDrifted = InvokeCli("agents", "check", modDir, "--json");
        Assert.That(checkDrifted.ExitCode, Is.Not.EqualTo(0));
        var driftJson = JsonDocument.Parse(checkDrifted.StdOut).RootElement;
        Assert.That(driftJson.GetProperty("status").GetString(), Is.EqualTo("drifted"));
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void All_11_roles_overridden_stays_strictly_under_3200_bytes(AgentsToolMode mode)
    {
        var modDir = CreateMod($"AllRoles-{mode}", "author.allroles", "All Roles Overridden Mod", ModTemplateKind.Harmony);

        var roleEntries = string.Join(",\n", AllElevenRoles.Select(r =>
            $$"""      "{{r}}": { "provider": "anthropic", "model": "claude-sonnet-4-6-20261215-extended-context-preview-edition", "tier": "balanced", "effort": "high", "fallback": { "provider": "openai", "model": "gpt-5-mini-fallback-tier-edition", "tier": "fast" } }"""));

        File.WriteAllText(Path.Combine(modDir, "subcore.json"), $$"""
            {
              "docs_slug": "all-roles",
              "test_profile": "default",
              "models": {
                "enabled": true,
                "roles": {
            {{roleEntries}}
                }
              }
            }
            """);

        var result = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode));
        Assert.That(result.Ok, Is.True, result.Error);

        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        const string expectedOverflowInspect = "more; see subcore config roles show --mod .";
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(Encoding.UTF8.GetByteCount(content), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(content, Does.Contain("## Model Routing"));
            Assert.That(content, Does.Contain(expectedOverflowInspect));
            Assert.That(result.Warnings, Is.Empty);
        }
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void All_11_roles_overridden_with_parallel_enabled_keeps_parallel_line_under_budget(AgentsToolMode mode)
    {
        var modDir = CreateMod($"AllRolesParallel-{mode}", "author.allrolesparallel", "All Roles Parallel Mod", ModTemplateKind.Harmony);

        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """
            {
              "docs_slug": "all-roles-parallel",
              "test_profile": "default",
              "models": {
                "enabled": true,
                "parallel": {
                  "enabled": true,
                  "max_agents": 6
                },
                "aliases": {
                  "deep": { "provider": "claude", "model": "opus", "tier": "deep", "effort": "high" },
                  "code": { "provider": "codex", "model": "gpt-6.1-sol", "tier": "balanced", "effort": "medium" },
                  "design": { "provider": "antigravity", "model": "gemini-4-neon", "tier": "deep", "effort": "high" },
                  "fast": { "provider": "antigravity", "model": "gemini-4-hydrogen", "tier": "fast", "effort": "low" }
                },
                "roles": {
                  "architect": { "use": "deep", "effort": "xhigh", "fallback": "design" },
                  "reviewer": { "use": "deep", "effort": "high", "fallback": "code" },
                  "implementer": { "use": "code", "effort": "medium", "fallback": "fast" },
                  "migrator": { "use": "code", "effort": "high", "fallback": "design" },
                  "runner": { "use": "code", "effort": "low", "fallback": "fast" },
                  "artist": { "use": "design", "effort": "high", "fallback": "deep" },
                  "designer": { "use": "design", "effort": "high", "fallback": "deep" },
                  "navigator": { "use": "fast", "effort": "low", "fallback": "code" },
                  "researcher": { "use": "fast", "effort": "low", "fallback": "code" },
                  "triager": { "use": "fast", "effort": "medium", "fallback": "code" },
                  "publisher": { "use": "fast", "effort": "low", "fallback": "code" }
                }
              }
            }
            """);

        var result = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode));
        Assert.That(result.Ok, Is.True, result.Error);

        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(Encoding.UTF8.GetByteCount(content), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(content, Does.Contain("Parallel work: on."));
            Assert.That(content, Does.Contain("up to 6 subagents"));
        }
    }

    [Test]
    public void Large_mod_keeps_routing_and_warns_when_parallel_line_does_not_fit_budget()
    {
        var modDir = CreateMod("LargeHarmonyMod", "author.large.harmony.medieval.overhaul.expanded", "Large Harmony Medieval Overhaul Expanded Edition", ModTemplateKind.Harmony);
        Directory.CreateDirectory(Path.Combine(modDir, "Scenarios"));
        Directory.CreateDirectory(Path.Combine(modDir, "Tests", "LargeHarmonyTests"));
        File.WriteAllText(Path.Combine(modDir, "Tests", "LargeHarmonyTests", "LargeHarmonyTests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");

        Directory.Delete(Path.Combine(modDir, "Source"), recursive: true);
        var moduleACsproj = Path.Combine(modDir, "Source", "1.7", "Modules", "CoreFrameworkRuntime", "LargeHarmonyMedievalOverhaulCoreFramework.csproj");
        var moduleBCsproj = Path.Combine(modDir, "Source", "1.7", "Modules", "CombatExtendedCompat", "LargeHarmonyMedievalOverhaulCombatCompat.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(moduleACsproj)!);
        Directory.CreateDirectory(Path.GetDirectoryName(moduleBCsproj)!);
        const string csprojTemplate = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <AssemblyName>{0}</AssemblyName>
                <OutputPath>../../../../1.7/Assemblies/</OutputPath>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Krafs.Rimworld.Ref" Version="1.7.5028" ExcludeAssets="runtime" />
                <PackageReference Include="Lib.Harmony.Ref" Version="3.0.0-rc.11" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """;
        File.WriteAllText(moduleACsproj, string.Format(csprojTemplate, "LargeHarmonyMedievalOverhaulCoreFramework"));
        File.WriteAllText(moduleBCsproj, string.Format(csprojTemplate, "LargeHarmonyMedievalOverhaulCombatCompat"));

        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>author.large.harmony.medieval.overhaul.expanded</packageId>
              <name>Large Harmony Medieval Overhaul Expanded Edition</name>
              <author>RimWorldModdingCollectiveAndContributors</author>
              <supportedVersions>
                <li>1.6</li>
                <li>1.7</li>
              </supportedVersions>
              <description>Large mod near AGENTS.md byte budget.</description>
              <modDependencies>
                <li><packageId>brrainz.harmony</packageId><displayName>Harmony</displayName></li>
                <li><packageId>rimworld.overhaul.shared.framework.core.library</packageId><displayName>Core Library</displayName></li>
                <li><packageId>rimworld.overhaul.medieval.factions.expansion</packageId><displayName>Medieval Factions</displayName></li>
                <li><packageId>rimworld.overhaul.biotech.genetics.integration</packageId><displayName>Biotech Genetics</displayName></li>
                <li><packageId>ceteam.combatextended.ballistics.compat.layer</packageId><displayName>Combat Extended</displayName></li>
              </modDependencies>
            </ModMetaData>
            """);

        File.WriteAllText(Path.Combine(modDir, "LoadFolders.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.7>
                <li>/</li>
                <li>1.7/CoreOverhaulContent</li>
                <li>1.7/Compat/CombatExtendedIntegration</li>
              </v1.7>
            </loadFolders>
            """);

        const string modelsBody = """
                "enabled": true,
                "aliases": {
                  "deep": { "provider": "claude", "model": "opus", "tier": "deep", "effort": "high" },
                  "code": { "provider": "codex", "model": "gpt-6.1-sol", "tier": "balanced", "effort": "medium" },
                  "design": { "provider": "antigravity", "model": "gemini-4-neon", "tier": "deep", "effort": "high" },
                  "fast": { "provider": "antigravity", "model": "gemini-4-hydrogen", "tier": "fast", "effort": "low" }
                },
                "roles": {
                  "architect": { "use": "deep", "effort": "xhigh", "fallback": "design" },
                  "reviewer": { "use": "deep", "effort": "high", "fallback": "code" },
                  "implementer": { "use": "code", "effort": "medium", "fallback": "fast" },
                  "migrator": { "use": "code", "effort": "high", "fallback": "design" },
                  "runner": { "use": "code", "effort": "low", "fallback": "fast" },
                  "artist": { "use": "design", "effort": "high", "fallback": "deep" },
                  "designer": { "use": "design", "effort": "high", "fallback": "deep" },
                  "navigator": { "use": "fast", "effort": "low", "fallback": "code" },
                  "researcher": { "use": "fast", "effort": "low", "fallback": "code" },
                  "triager": { "use": "fast", "effort": "medium", "fallback": "code" },
                  "publisher": { "use": "fast", "effort": "low", "fallback": "code" }
                }
            """;

        var subcoreJsonPath = Path.Combine(modDir, "subcore.json");
        File.WriteAllText(subcoreJsonPath, $$"""
            {
              "docs_slug": "large-harmony-overhaul",
              "test_profile": "medieval-with-combat-extended",
              "models": {
            {{modelsBody}}
              }
            }
            """);

        var withoutParallel = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: AgentsToolMode.Both, Overwrite: true));
        Assert.That(withoutParallel.Ok, Is.True, withoutParallel.Error);
        var contentWithoutParallel = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        var hasRoutingWithoutParallel = contentWithoutParallel.Contains("Model routing:", StringComparison.Ordinal)
            || contentWithoutParallel.Contains("## Model Routing", StringComparison.Ordinal);
        Assert.That(hasRoutingWithoutParallel, Is.True, "Precondition: the same mod without parallel must include model routing.");
        Assert.That(withoutParallel.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));

        File.WriteAllText(subcoreJsonPath, $$"""
            {
              "docs_slug": "large-harmony-overhaul",
              "test_profile": "medieval-with-combat-extended",
              "models": {
                "parallel": {
                  "enabled": true,
                  "max_agents": 6
                },
            {{modelsBody}}
              }
            }
            """);

        var withParallel = AgentsFileGenerator.Sync(new AgentsRequest(modDir, Mode: AgentsToolMode.Both));
        Assert.That(withParallel.Ok, Is.True, withParallel.Error);
        var contentWithParallel = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));

        var checkResult = AgentsFileGenerator.Check(new AgentsRequest(modDir, Mode: AgentsToolMode.Both));
        Assert.That(checkResult.Ok, Is.True, checkResult.Error);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withParallel.ManagedByteCount, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(Encoding.UTF8.GetByteCount(contentWithParallel), Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(contentWithParallel, Does.Not.Contain("Parallel work:"), "Precondition: parallel line should not fit in this block.");
            Assert.That(contentWithParallel, Is.EqualTo(contentWithoutParallel));
            Assert.That(withParallel.Warnings, Has.Some.Contains("parallel work"));
            Assert.That(checkResult.Warnings, Has.Some.Contains("parallel work"));
        }
    }

    [Test]
    public void SyncAll_and_CheckAll_isolate_broken_mod_while_healthy_sibling_succeeds()
    {
        var projectsDir = Path.Combine(_temp, "Projects");
        var modA = CreateModIn(projectsDir, "ModA", "author.moda", "Mod A", ModTemplateKind.Xml);
        var modB = CreateModIn(projectsDir, "ModB", "author.modb", "Mod B", ModTemplateKind.Xml);

        File.WriteAllText(Path.Combine(modA, "subcore.json"), """
            {
              "docs_slug": "mod-a",
              "models": {
                "enabled": true,
                "roles": {
                  "implementer": { "use": "nonexistent_alias" }
                }
              }
            }
            """);

        var syncAll = AgentsFileGenerator.SyncAll(projectsDir);
        var checkAll = AgentsFileGenerator.CheckAll(projectsDir);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncAll.Ok, Is.False);
            Assert.That(syncAll.Mods, Has.Count.EqualTo(2));
            var syncA = syncAll.Mods.Single(m => m.TargetDir == modA);
            var syncB = syncAll.Mods.Single(m => m.TargetDir == modB);
            Assert.That(syncA.Ok, Is.False);
            Assert.That(syncA.Error, Does.Contain("nonexistent_alias"));
            Assert.That(syncB.Ok, Is.True, syncB.Error);
            Assert.That(File.Exists(Path.Combine(modB, "AGENTS.md")), Is.True);

            Assert.That(checkAll.Ok, Is.False);
            Assert.That(checkAll.Mods, Has.Count.EqualTo(2));
            var checkA = checkAll.Mods.Single(m => m.TargetDir == modA);
            var checkB = checkAll.Mods.Single(m => m.TargetDir == modB);
            Assert.That(checkA.Ok, Is.False);
            Assert.That(checkA.Error, Does.Contain("nonexistent_alias"));
            Assert.That(checkB.Ok, Is.True, checkB.Error);
        }
    }

    [Test]
    public void Mod_only_enabled_models_without_overrides_does_not_claim_global_config()
    {
        var modDir = CreateMod("ModOnlyEnabled", "author.modonly", "Mod Only Enabled", ModTemplateKind.Xml);
        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """
            {
              "docs_slug": "mod-only",
              "models": {
                "enabled": true
              }
            }
            """);

        var mcpInit = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: AgentsToolMode.Mcp, Overwrite: true));
        Assert.That(mcpInit.Ok, Is.True, mcpInit.Error);
        var mcpContent = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mcpContent, Does.Not.Contain("via global config"));
            Assert.That(mcpContent, Does.Contain("enabled in `subcore.json`"));
            Assert.That(mcpContent, Does.Contain("subcore config roles show --mod ."));
            Assert.That(mcpContent, Does.Not.Contain("subcore_config(action=\"get\")"));
        }

        var cliInit = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: AgentsToolMode.Cli, Overwrite: true));
        Assert.That(cliInit.Ok, Is.True, cliInit.Error);
        var cliContent = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cliContent, Does.Not.Contain("via global config"));
            Assert.That(cliContent, Does.Contain("enabled in `subcore.json`"));
            Assert.That(cliContent, Does.Contain("subcore config roles show --mod ."));
            Assert.That(cliContent, Does.Not.Contain("subcore_config"));
        }
    }

    [Test]
    public void Invalid_subcore_json_fails_Sync_and_Check_and_isolates_broken_mod_in_SyncAll()
    {
        var projectsDir = Path.Combine(_temp, "InvalidSubcoreJsonProjects");
        var brokenMod = CreateModIn(projectsDir, "BrokenMod", "author.broken", "Broken Mod", ModTemplateKind.Xml);
        var healthyMod = CreateModIn(projectsDir, "HealthyMod", "author.healthy", "Healthy Mod", ModTemplateKind.Xml);

        File.WriteAllText(Path.Combine(brokenMod, "subcore.json"), """
            {
              "docs_slug": "broken-mod",
              "models": {
                "enabled": true,
                "roles": {
                  "architect": { "provider": "claude", "tier": "deep", "read_only": false }
                }
              }
            }
            """);

        var syncSingle = AgentsFileGenerator.Sync(new AgentsRequest(brokenMod));
        var checkSingle = AgentsFileGenerator.Check(new AgentsRequest(brokenMod));
        var syncAll = AgentsFileGenerator.SyncAll(projectsDir);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncSingle.Ok, Is.False);
            Assert.That(syncSingle.Error, Does.Contain("architect"));
            Assert.That(checkSingle.Ok, Is.False);
            Assert.That(checkSingle.Error, Does.Contain("architect"));

            Assert.That(syncAll.Ok, Is.False);
            Assert.That(syncAll.Mods, Has.Count.EqualTo(2));
            var syncBroken = syncAll.Mods.Single(m => m.TargetDir == brokenMod);
            var syncHealthy = syncAll.Mods.Single(m => m.TargetDir == healthyMod);
            Assert.That(syncBroken.Ok, Is.False);
            Assert.That(syncBroken.Error, Does.Contain("architect"));
            Assert.That(syncHealthy.Ok, Is.True, syncHealthy.Error);
            Assert.That(File.Exists(Path.Combine(healthyMod, "AGENTS.md")), Is.True);
        }
    }

    [Test]
    public void Cli_mode_global_routing_references_subcore_config_roles_show_in_mod_and_workspace()
    {
        var wsDir = Path.Combine(_temp, "CliRoutingWs");
        Directory.CreateDirectory(wsDir);
        var modDir = CreateModIn(wsDir, "CliRoutingMod", "author.clirouting", "CLI Routing Mod", ModTemplateKind.Xml);

        var globalModels = new ModelsConfig { Enabled = true };

        var modInit = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: AgentsToolMode.Cli, GlobalModels: globalModels));
        Assert.That(modInit.Ok, Is.True, modInit.Error);
        var modContent = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));

        var wsInit = AgentsFileGenerator.Init(new AgentsRequest(wsDir, Mode: AgentsToolMode.Cli, Workspace: true, GlobalModels: globalModels));
        Assert.That(wsInit.Ok, Is.True, wsInit.Error);
        var wsContent = File.ReadAllText(Path.Combine(wsDir, "AGENTS.md"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(modContent, Does.Contain("subcore config roles show"));
            Assert.That(modContent, Does.Not.Contain("subcore_config"));
            Assert.That(wsContent, Does.Contain("subcore config roles show"));
            Assert.That(wsContent, Does.Not.Contain("subcore_config"));
        }
    }

    [Test]
    public void Scaffold_and_adopt_with_global_models_pass_immediate_agents_check()
    {
        var globalModels = new ModelsConfig { Enabled = true };

        var scaffoldDir = Path.Combine(_temp, "ScaffoldedMod");
        var scaffoldResult = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: scaffoldDir,
            Name: "Scaffolded Mod",
            Author: "Author",
            PackageId: "author.scaffolded",
            Template: ModTemplateKind.Xml,
            InitGit: false,
            GlobalModels: globalModels));
        Assert.That(scaffoldResult.Ok, Is.True, scaffoldResult.Error);

        var scaffoldCheck = AgentsFileGenerator.Check(new AgentsRequest(scaffoldDir, GlobalModels: globalModels));
        Assert.That(scaffoldCheck.Ok, Is.True, scaffoldCheck.Error);
        Assert.That(scaffoldCheck.Status, Is.EqualTo(AgentsCheckStatus.UpToDate));

        var adoptDir = Path.Combine(_temp, "AdoptedMod");
        Directory.CreateDirectory(Path.Combine(adoptDir, "About"));
        File.WriteAllText(Path.Combine(adoptDir, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>author.adopted</packageId>
              <name>Adopted Mod</name>
              <author>Author</author>
              <supportedVersions><li>1.7</li></supportedVersions>
              <description>Adopt test.</description>
            </ModMetaData>
            """);

        var adoptResult = ModAdoptService.Adopt(new ModAdoptRequest(
            RepoRoot: adoptDir,
            DryRun: false,
            Confirm: true,
            GlobalModels: globalModels));
        Assert.That(adoptResult.Ok, Is.True, adoptResult.Error);

        var adoptCheck = AgentsFileGenerator.Check(new AgentsRequest(adoptDir, GlobalModels: globalModels));
        Assert.That(adoptCheck.Ok, Is.True, adoptCheck.Error);
        Assert.That(adoptCheck.Status, Is.EqualTo(AgentsCheckStatus.UpToDate));
    }

    [Test]
    public void Parallel_line_exact_byte_boundary_fits_at_3199_and_warns_at_one_byte_more()
    {
        var modDir = CreateMod("ParallelBoundary", "author.parallel.boundary", "Parallel Boundary", ModTemplateKind.Xml);
        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """
            {
              "docs_slug": "parallel-boundary",
              "test_profile": "default",
              "models": {
                "parallel": {
                  "enabled": true,
                  "max_agents": 4
                }
              }
            }
            """);

        var (lastFitLen, lastFit, overflow) = FindExactBoundary(
            authorLen => RenderModWithAuthorLength(modDir, "author.parallel.boundary", "Parallel Boundary", authorLen, globalModels: null),
            content => content.Contains("Parallel work:", StringComparison.Ordinal));

        var checkAtOverflow = AgentsFileGenerator.Check(new AgentsRequest(modDir, Shims: [], GlobalModels: null));
        Assert.That(checkAtOverflow.Ok, Is.True, checkAtOverflow.Error);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastFitLen, Is.GreaterThan(0));
            Assert.That(lastFit.RealBytes, Is.EqualTo(AgentsFileGenerator.MaxManagedUtf8Bytes - 1));
            Assert.That(lastFit.Result.ManagedByteCount, Is.EqualTo(lastFit.RealBytes));
            Assert.That(lastFit.Content, Does.Contain("Parallel work: on."));
            Assert.That(lastFit.Result.Warnings, Is.Empty);

            Assert.That(overflow.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(overflow.Result.ManagedByteCount, Is.EqualTo(overflow.RealBytes));
            Assert.That(overflow.Content, Does.Not.Contain("Parallel work:"));
            Assert.That(overflow.Result.Warnings, Contains.Item("AGENTS.md has no room for this mod's parallel work setting."));
            Assert.That(checkAtOverflow.Warnings, Contains.Item("AGENTS.md has no room for this mod's parallel work setting."));
        }
    }

    [Test]
    public void Mod_routing_notice_exact_byte_boundary_fits_at_3199_and_warns_at_one_byte_more()
    {
        var modDir = CreateMod("RoutingBoundary", "author.routing.boundary", "Routing Boundary", ModTemplateKind.Xml);
        var globalEnabled = new ModelsConfig { Enabled = true };

        var (_, lastFit, overflow) = FindExactBoundary(
            authorLen => RenderModWithAuthorLength(modDir, "author.routing.boundary", "Routing Boundary", authorLen, globalEnabled),
            content => content.Contains("Model routing:", StringComparison.Ordinal));

        var checkAtOverflow = AgentsFileGenerator.Check(new AgentsRequest(modDir, Shims: [], GlobalModels: globalEnabled));
        Assert.That(checkAtOverflow.Ok, Is.True, checkAtOverflow.Error);

        var disabledResult = AgentsFileGenerator.Sync(new AgentsRequest(modDir, Shims: [], Overwrite: true, GlobalModels: new ModelsConfig { Enabled = false }));
        Assert.That(disabledResult.Ok, Is.True, disabledResult.Error);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastFit.RealBytes, Is.EqualTo(AgentsFileGenerator.MaxManagedUtf8Bytes - 1));
            Assert.That(lastFit.Result.ManagedByteCount, Is.EqualTo(lastFit.RealBytes));
            Assert.That(lastFit.Content, Does.Contain("Model routing:"));
            Assert.That(lastFit.Result.Warnings, Is.Empty);

            Assert.That(overflow.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(overflow.Result.ManagedByteCount, Is.EqualTo(overflow.RealBytes));
            Assert.That(overflow.Content, Does.Not.Contain("Model routing:"));
            Assert.That(overflow.Result.Warnings, Contains.Item("AGENTS.md has no room for this mod's model routing."));
            Assert.That(checkAtOverflow.Warnings, Contains.Item("AGENTS.md has no room for this mod's model routing."));
            Assert.That(disabledResult.Warnings, Is.Empty);
        }
    }

    [Test]
    public void Parallel_fits_while_routing_does_not_fit_beside_it_at_exact_boundary()
    {
        var modDir = CreateMod("ParallelRoutingBoundary", "author.parallel.routing", "Parallel Routing", ModTemplateKind.Xml);
        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """
            {
              "docs_slug": "parallel-routing",
              "test_profile": "default",
              "models": {
                "parallel": {
                  "enabled": true,
                  "max_agents": 4
                }
              }
            }
            """);
        var globalEnabled = new ModelsConfig { Enabled = true };

        var (_, lastBothFit, routingDropped) = FindExactBoundary(
            authorLen => RenderModWithAuthorLength(modDir, "author.parallel.routing", "Parallel Routing", authorLen, globalEnabled),
            content => content.Contains("Model routing:", StringComparison.Ordinal)
                && content.Contains("Parallel work:", StringComparison.Ordinal));

        var checkAfterDrop = AgentsFileGenerator.Check(new AgentsRequest(modDir, Shims: [], GlobalModels: globalEnabled));
        Assert.That(checkAfterDrop.Ok, Is.True, checkAfterDrop.Error);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastBothFit.RealBytes, Is.EqualTo(AgentsFileGenerator.MaxManagedUtf8Bytes - 1));
            Assert.That(lastBothFit.Result.ManagedByteCount, Is.EqualTo(lastBothFit.RealBytes));
            Assert.That(lastBothFit.Content, Does.Contain("Model routing:"));
            Assert.That(lastBothFit.Content, Does.Contain("Parallel work: on."));
            Assert.That(lastBothFit.Result.Warnings, Is.Empty);

            Assert.That(routingDropped.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(routingDropped.Result.ManagedByteCount, Is.EqualTo(routingDropped.RealBytes));
            Assert.That(routingDropped.Content, Does.Contain("Parallel work: on."));
            Assert.That(routingDropped.Content, Does.Not.Contain("Model routing:"));
            Assert.That(routingDropped.Result.Warnings, Contains.Item("AGENTS.md has no room for this mod's model routing."));
            Assert.That(routingDropped.Result.Warnings, Does.Not.Contain("AGENTS.md has no room for this mod's parallel work setting."));
            Assert.That(checkAfterDrop.Warnings, Contains.Item("AGENTS.md has no room for this mod's model routing."));
            Assert.That(checkAfterDrop.Warnings, Does.Not.Contain("AGENTS.md has no room for this mod's parallel work setting."));
        }
    }

    [Test]
    public void Mod_routing_overrides_warn_when_falling_back_to_notice_or_omitted()
    {
        var modDir = CreateMod("OverridesBoundary", "author.overrides.boundary", "Overrides Boundary", ModTemplateKind.Xml);
        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """
            {
              "docs_slug": "overrides-boundary",
              "test_profile": "default",
              "models": {
                "enabled": true,
                "roles": {
                  "architect": { "provider": "anthropic", "model": "claude-opus-4-6-extended", "tier": "deep", "effort": "high" },
                  "implementer": { "provider": "openai", "model": "gpt-5.4-codex-extended", "tier": "balanced", "effort": "medium" },
                  "reviewer": { "provider": "anthropic", "model": "claude-sonnet-4-6-extended", "tier": "balanced", "effort": "high" }
                }
              }
            }
            """);

        // Find exact boundary where overrides list still fits (at least partially) vs falls back to notice.
        var (_, lastOverridesFit, noticeOnly) = FindExactBoundary(
            authorLen => RenderModWithAuthorLength(modDir, "author.overrides.boundary", "Overrides Boundary", authorLen, globalModels: null),
            content => content.Contains("## Model Routing", StringComparison.Ordinal));

        // Now find exact boundary where the generic notice fits vs nothing fits.
        var (_, lastNoticeFit, nothingFits) = FindExactBoundary(
            authorLen => RenderModWithAuthorLength(modDir, "author.overrides.boundary", "Overrides Boundary", authorLen, globalModels: null),
            content => content.Contains("Model routing:", StringComparison.Ordinal)
                || content.Contains("## Model Routing", StringComparison.Ordinal));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastOverridesFit.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(lastOverridesFit.Content, Does.Contain("## Model Routing"));
            Assert.That(lastOverridesFit.Content, Does.Contain("more; see subcore config roles show --mod ."));
            Assert.That(lastOverridesFit.Result.Warnings, Is.Empty);

            Assert.That(noticeOnly.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(noticeOnly.Content, Does.Not.Contain("## Model Routing"));
            Assert.That(noticeOnly.Content, Does.Contain("Model routing:"));
            Assert.That(noticeOnly.Result.Warnings, Contains.Item("AGENTS.md has no room to list this mod's model routing overrides."));
            Assert.That(noticeOnly.Result.Warnings, Does.Not.Contain("AGENTS.md has no room for this mod's model routing."));

            Assert.That(lastNoticeFit.RealBytes, Is.EqualTo(AgentsFileGenerator.MaxManagedUtf8Bytes - 1));
            Assert.That(lastNoticeFit.Result.ManagedByteCount, Is.EqualTo(lastNoticeFit.RealBytes));
            Assert.That(lastNoticeFit.Content, Does.Contain("Model routing:"));
            Assert.That(lastNoticeFit.Result.Warnings, Contains.Item("AGENTS.md has no room to list this mod's model routing overrides."));

            Assert.That(nothingFits.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(nothingFits.Result.ManagedByteCount, Is.EqualTo(nothingFits.RealBytes));
            Assert.That(nothingFits.Content, Does.Not.Contain("## Model Routing"));
            Assert.That(nothingFits.Content, Does.Not.Contain("Model routing:"));
            Assert.That(nothingFits.Result.Warnings, Contains.Item("AGENTS.md has no room for this mod's model routing."));
            Assert.That(nothingFits.Result.Warnings, Does.Not.Contain("AGENTS.md has no room to list this mod's model routing overrides."));
        }
    }

    [Test]
    public void Workspace_routing_notice_exact_byte_boundary_fits_at_3199_and_warns_in_result_and_report()
    {
        var wsDir = Path.Combine(_temp, "WsRoutingBoundary");
        Directory.CreateDirectory(wsDir);
        var modDir = CreateModIn(wsDir, "ModOne", "author.modone", "Mod One", ModTemplateKind.Xml);
        var globalEnabled = new ModelsConfig { Enabled = true };

        var (_, lastFit, overflow) = FindExactBoundary(
            pkgLen => RenderWorkspaceWithModPackageIdLength(wsDir, modDir, pkgLen, globalEnabled),
            content => content.Contains("Model routing:", StringComparison.Ordinal));

        var checkAtOverflow = AgentsFileGenerator.Check(new AgentsRequest(wsDir, Workspace: true, Shims: [], GlobalModels: globalEnabled));
        Assert.That(checkAtOverflow.Ok, Is.True, checkAtOverflow.Error);

        var syncReport = AgentsFileGenerator.FormatReport(overflow.Result);
        var checkReport = AgentsFileGenerator.FormatReport(checkAtOverflow);

        var disabledResult = AgentsFileGenerator.Sync(new AgentsRequest(wsDir, Workspace: true, Shims: [], Overwrite: true, GlobalModels: new ModelsConfig { Enabled = false }));
        Assert.That(disabledResult.Ok, Is.True, disabledResult.Error);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastFit.RealBytes, Is.EqualTo(AgentsFileGenerator.MaxManagedUtf8Bytes - 1));
            Assert.That(lastFit.Result.ManagedByteCount, Is.EqualTo(lastFit.RealBytes));
            Assert.That(lastFit.Content, Does.Contain("Model routing: enabled via global config"));
            Assert.That(lastFit.Result.Warnings, Is.Empty);

            Assert.That(overflow.RealBytes, Is.LessThan(AgentsFileGenerator.MaxManagedUtf8Bytes));
            Assert.That(overflow.Result.ManagedByteCount, Is.EqualTo(overflow.RealBytes));
            Assert.That(overflow.Content, Does.Not.Contain("Model routing:"));
            Assert.That(overflow.Result.Warnings, Contains.Item("AGENTS.md has no room for the model routing note."));
            Assert.That(checkAtOverflow.Warnings, Contains.Item("AGENTS.md has no room for the model routing note."));
            Assert.That(syncReport, Does.Contain("AGENTS.md has no room for the model routing note."));
            Assert.That(checkReport, Does.Contain("AGENTS.md has no room for the model routing note."));
            Assert.That(disabledResult.Warnings, Is.Empty);
        }
    }

    private readonly record struct RenderedAgents(AgentsActionResult Result, string Content, int RealBytes);

    private static (int LastFitLength, RenderedAgents LastFit, RenderedAgents Overflow) FindExactBoundary(
        Func<int, RenderedAgents> renderAtLength,
        Func<string, bool> predicate)
    {
        var baseline = renderAtLength(1);
        Assert.That(predicate(baseline.Content), Is.True, "Precondition: feature must fit at baseline length 1.");

        // Jump close to the budget, then grow 1 ASCII byte at a time across the exact boundary.
        var startLen = Math.Max(1, AgentsFileGenerator.MaxManagedUtf8Bytes - baseline.RealBytes - 8);
        var current = renderAtLength(startLen);
        while (!predicate(current.Content) && startLen > 1)
        {
            startLen = Math.Max(1, startLen - 64);
            current = renderAtLength(startLen);
        }

        Assert.That(predicate(current.Content), Is.True, "Precondition: feature must fit at startLen.");

        var length = startLen;
        var lastFit = current;
        while (length < AgentsFileGenerator.MaxManagedUtf8Bytes)
        {
            var next = renderAtLength(length + 1);
            if (!predicate(next.Content))
                return (length, lastFit, next);

            length++;
            lastFit = next;
        }

        Assert.Fail("Could not reach the exact byte boundary within MaxManagedUtf8Bytes.");
        return default;
    }

    private static RenderedAgents RenderModWithAuthorLength(
        string modDir,
        string packageId,
        string name,
        int authorLength,
        ModelsConfig? globalModels)
    {
        var author = new string('a', authorLength);
        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <author>{author}</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Boundary test mod.</description>
            </ModMetaData>
            """);

        var result = AgentsFileGenerator.Sync(new AgentsRequest(modDir, Shims: [], Overwrite: true, GlobalModels: globalModels));
        Assert.That(result.Ok, Is.True, result.Error);
        var content = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        return new RenderedAgents(result, content, Encoding.UTF8.GetByteCount(content));
    }

    private static RenderedAgents RenderWorkspaceWithModPackageIdLength(
        string wsDir,
        string modDir,
        int packageIdSuffixLength,
        ModelsConfig? globalModels)
    {
        var packageId = "author." + new string('a', packageIdSuffixLength);
        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>Mod One</name>
              <author>TestAuthor</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Workspace boundary test mod.</description>
            </ModMetaData>
            """);

        var result = AgentsFileGenerator.Sync(new AgentsRequest(wsDir, Workspace: true, Shims: [], Overwrite: true, GlobalModels: globalModels));
        Assert.That(result.Ok, Is.True, result.Error);
        var content = File.ReadAllText(Path.Combine(wsDir, "AGENTS.md"));
        return new RenderedAgents(result, content, Encoding.UTF8.GetByteCount(content));
    }

    private string CreateMod(string folderName, string packageId, string name, ModTemplateKind kind) =>
        CreateModIn(_temp, folderName, packageId, name, kind);

    private static string CreateModIn(string parentDir, string folderName, string packageId, string name, ModTemplateKind kind)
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
}
