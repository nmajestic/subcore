using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ModelContextProtocol.Client;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Scaffold;
using Subcore.Link;
using Subcore.Mcp;

namespace Subcore.Tests;

[NonParallelizable]
public class TokenBudgetV160Tests
{
    private const int ManagedAgentsMaxBytes = 3200;
    private const int McpToolsExpectedCount = 14;
    private const int McpToolsMaxBytes = 14500;
    private const int McpInstructionsMaxBytes = 1400;
    private const int McpInstructionsStrictMaxBytes = 1024;

    private string _temp = null!;
    private string? _origConfigHome;
    private string? _origAppData;
    private string? _origCacheHome;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-v160-audit-").FullName;
        _origConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        _origAppData = Environment.GetEnvironmentVariable("APPDATA");
        _origCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

        var home = Path.Combine(_temp, "home");
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", home);
        Environment.SetEnvironmentVariable("APPDATA", home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", home);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _origConfigHome);
        Environment.SetEnvironmentVariable("APPDATA", _origAppData);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _origCacheHome);
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [Test]
    public void Version_markers_match_directory_build_props()
    {
        var expectedVersion = XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props"))
            .Descendants("Version")
            .Single()
            .Value;

        var probeVersion = JsonNode.Parse(McpStartupProbe.InitializeRequest)?["params"]?["clientInfo"]?["version"]?.GetValue<string>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(SubcoreVersion.Current, Is.EqualTo(expectedVersion));
            Assert.That(LinkMarkers.LinkVersion, Is.EqualTo(expectedVersion));
            Assert.That(probeVersion, Is.EqualTo(expectedVersion));
        }
    }

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public async Task Mcp_tools_count_and_schema_and_instructions_stay_within_v160_budget()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(game.Temp, "projects")).FullName;

        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-v160-audit",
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

        await using var client = await McpClient.CreateAsync(transport);

        var tools = (await client.ListToolsAsync()).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        var toolsArrayBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool)));
        var instructions = client.ServerInstructions ?? string.Empty;
        var instructionsBytes = Encoding.UTF8.GetByteCount(instructions);
        var staticInstructionsBytes = Encoding.UTF8.GetByteCount(SubcoreServer.Instructions);

        TestContext.Out.WriteLine($"ListToolsAsync count: {tools.Count}");
        TestContext.Out.WriteLine($"Tools array UTF-8 bytes: {toolsArrayBytes}");
        TestContext.Out.WriteLine($"ServerInstructions UTF-8 bytes: {instructionsBytes}");
        TestContext.Out.WriteLine($"SubcoreServer.Instructions UTF-8 bytes: {staticInstructionsBytes}");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(tools, Has.Count.EqualTo(McpToolsExpectedCount));
            Assert.That(toolsArrayBytes, Is.LessThan(McpToolsMaxBytes));
            Assert.That(instructionsBytes, Is.LessThan(McpInstructionsMaxBytes));
            Assert.That(instructionsBytes, Is.LessThan(McpInstructionsStrictMaxBytes));
            Assert.That(staticInstructionsBytes, Is.LessThan(McpInstructionsStrictMaxBytes));
        }
    }

    [Test]
    public void T3_managed_agents_block_stays_under_3200_bytes_when_routing_off_and_on_with_all_11_roles()
    {
        var nullRules = PluginBundle.RulesAgentsMarkdown(models: null);
        var nullWrapped = WrapT3ManagedBlock(nullRules);
        var nullBytes = Encoding.UTF8.GetByteCount(nullWrapped);

        var disabledModels = new ModelsConfig
        {
            Enabled = false,
            Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
            {
                ["opus"] = new() { Provider = "claude", Model = "claude-opus-4-6", Tier = "deep", Effort = "high" },
            },
            Roles = BuiltInRoles.All.ToDictionary(
                r => r.Name,
                _ => new RoleBindingConfig { Use = "opus" },
                StringComparer.Ordinal),
        };
        var offRules = PluginBundle.RulesAgentsMarkdown(disabledModels);
        var offWrapped = WrapT3ManagedBlock(offRules);
        var offBytes = Encoding.UTF8.GetByteCount(offWrapped);

        var onModels = new ModelsConfig
        {
            Enabled = true,
            Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
            {
                ["deep"] = new() { Provider = "anthropic", Model = "claude-opus-4-6", Tier = "deep", Effort = "high" },
                ["fast"] = new() { Provider = "openai", Model = "gpt-5-mini", Tier = "fast", Effort = "low" },
            },
            Roles = BuiltInRoles.All.ToDictionary(
                r => r.Name,
                r => r.Name == "architect"
                    ? new RoleBindingConfig
                    {
                        Use = "deep",
                        Fallback = new RoleFallbackConfig { Use = "fast" },
                    }
                    : new RoleBindingConfig
                    {
                        Provider = "anthropic",
                        Model = "claude-sonnet-4-6",
                        Tier = "balanced",
                        Effort = "medium",
                        Fallback = new RoleFallbackConfig { Use = "fast" },
                    },
                StringComparer.Ordinal),
        };
        var onRules = PluginBundle.RulesAgentsMarkdown(onModels);
        var onWrapped = WrapT3ManagedBlock(onRules);
        var onBytes = Encoding.UTF8.GetByteCount(onWrapped);

        TestContext.Out.WriteLine($"T3 AGENTS.md wrapped (null): {nullBytes} B");
        TestContext.Out.WriteLine($"T3 AGENTS.md wrapped (off): {offBytes} B");
        TestContext.Out.WriteLine($"T3 AGENTS.md wrapped (on, 11 roles): {onBytes} B");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nullBytes, Is.LessThan(ManagedAgentsMaxBytes));
            Assert.That(offBytes, Is.LessThan(ManagedAgentsMaxBytes));
            Assert.That(offWrapped, Is.EqualTo(nullWrapped));
            Assert.That(nullRules, Does.Not.Contain("## Role Routing"));
            Assert.That(offRules, Does.Not.Contain("## Role Routing"));

            Assert.That(onBytes, Is.LessThan(ManagedAgentsMaxBytes));
            Assert.That(onRules, Does.Contain("## Role Routing"));
            Assert.That(onRules, Does.Contain("Run each role on its target"));
            Assert.That(onRules, Does.Contain("`architect` is strictly read-only"));
            Assert.That(onRules, Does.Contain("| `architect` |"));
            Assert.That(onRules, Does.Contain("| ro |"));
        }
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
    public void Repo_mod_agents_stays_under_3200_bytes_when_routing_off_and_on_with_all_11_overrides(
        ModTemplateKind kind,
        AgentsToolMode mode)
    {
        var modDir = CreateMod($"Mod-{kind}-{mode}", $"author.v160.{kind}.{mode}".ToLowerInvariant(), $"V160 {kind}", kind);

        var disabledModels = new ModelsConfig
        {
            Enabled = false,
            Roles = BuiltInRoles.All.ToDictionary(
                r => r.Name,
                _ => new RoleBindingConfig { Provider = "openai", Model = "gpt-5.4", Effort = "high" },
                StringComparer.Ordinal),
        };

        var offResult = AgentsFileGenerator.Init(new AgentsRequest(modDir, Mode: mode, GlobalModels: disabledModels));
        Assert.That(offResult.Ok, Is.True, offResult.Error);

        var roleEntries = string.Join(",\n", BuiltInRoles.All.Select(r =>
            $$"""      "{{r.Name}}": { "provider": "anthropic", "model": "claude-sonnet-4-6-20261215-extended-context-preview-edition", "tier": "balanced", "effort": "high", "fallback": { "provider": "openai", "model": "gpt-5-mini-fallback-tier-edition", "tier": "fast" } }"""));

        File.WriteAllText(Path.Combine(modDir, "subcore.json"), $$"""
            {
              "docs_slug": "v160-audit",
              "test_profile": "default",
              "models": {
                "enabled": true,
                "roles": {
            {{roleEntries}}
                }
              }
            }
            """);

        var onModels = new ModelsConfig { Enabled = true };
        var onResult = AgentsFileGenerator.Sync(new AgentsRequest(modDir, Mode: mode, GlobalModels: onModels));
        Assert.That(onResult.Ok, Is.True, onResult.Error);

        var onContent = File.ReadAllText(Path.Combine(modDir, "AGENTS.md"));
        var onFileBytes = Encoding.UTF8.GetByteCount(onContent);

        TestContext.Out.WriteLine($"Mod AGENTS.md ({kind}/{mode}) off={offResult.ManagedByteCount} B, on={onResult.ManagedByteCount} B");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(offResult.ManagedByteCount, Is.LessThan(ManagedAgentsMaxBytes), $"Mod {kind}/{mode} (off) exceeded budget");
            Assert.That(onResult.ManagedByteCount, Is.LessThan(ManagedAgentsMaxBytes), $"Mod {kind}/{mode} (on) exceeded budget");
            Assert.That(onFileBytes, Is.LessThan(ManagedAgentsMaxBytes), $"Mod {kind}/{mode} (on file) exceeded budget");
            Assert.That(onContent, Does.Contain("## Model Routing"));
            Assert.That(onContent, Does.Contain("`architect`"));
        }
    }

    [TestCase(AgentsToolMode.Mcp)]
    [TestCase(AgentsToolMode.Cli)]
    [TestCase(AgentsToolMode.Both)]
    public void Repo_workspace_agents_stays_under_3200_bytes_when_routing_off_and_on_with_all_11_roles(AgentsToolMode mode)
    {
        var wsDir = Path.Combine(_temp, $"ws-{mode}");
        Directory.CreateDirectory(wsDir);
        CreateModIn(wsDir, "AlphaXml", "author.alpha", "Alpha XML", ModTemplateKind.Xml);
        CreateModIn(wsDir, "BetaHarmony", "author.beta", "Beta Harmony", ModTemplateKind.Harmony);

        var disabledModels = new ModelsConfig
        {
            Enabled = false,
            Roles = BuiltInRoles.All.ToDictionary(
                r => r.Name,
                _ => new RoleBindingConfig { Provider = "anthropic", Model = "claude-opus-4-6" },
                StringComparer.Ordinal),
        };

        var offResult = AgentsFileGenerator.Init(new AgentsRequest(wsDir, Mode: mode, Workspace: true, GlobalModels: disabledModels));
        Assert.That(offResult.Ok, Is.True, offResult.Error);

        var onModels = new ModelsConfig
        {
            Enabled = true,
            Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
            {
                ["opus"] = new() { Provider = "anthropic", Model = "claude-opus-4-6", Tier = "deep", Effort = "high" },
                ["mini"] = new() { Provider = "openai", Model = "gpt-5-mini", Tier = "fast" },
            },
            Roles = BuiltInRoles.All.ToDictionary(
                r => r.Name,
                _ => new RoleBindingConfig
                {
                    Use = "opus",
                    Fallback = new RoleFallbackConfig { Use = "mini" },
                },
                StringComparer.Ordinal),
        };

        var onResult = AgentsFileGenerator.Sync(new AgentsRequest(wsDir, Mode: mode, Workspace: true, GlobalModels: onModels));
        Assert.That(onResult.Ok, Is.True, onResult.Error);

        var onContent = File.ReadAllText(Path.Combine(wsDir, "AGENTS.md"));
        var onFileBytes = Encoding.UTF8.GetByteCount(onContent);

        TestContext.Out.WriteLine($"Workspace AGENTS.md ({mode}) off={offResult.ManagedByteCount} B, on={onResult.ManagedByteCount} B");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(offResult.ManagedByteCount, Is.LessThan(ManagedAgentsMaxBytes), $"Workspace {mode} (off) exceeded budget");
            Assert.That(onResult.ManagedByteCount, Is.LessThan(ManagedAgentsMaxBytes), $"Workspace {mode} (on) exceeded budget");
            Assert.That(onFileBytes, Is.LessThan(ManagedAgentsMaxBytes), $"Workspace {mode} (on file) exceeded budget");
            Assert.That(onContent, Does.Contain("Model routing: enabled via global config"));
            Assert.That(onContent, Does.Contain("`architect` strictly read-only"));
        }
    }

    private static string WrapT3ManagedBlock(string rulesMarkdown) =>
        $"{T3CodeBundleSync.BeginMarker}\n{rulesMarkdown.TrimEnd('\n')}\n{T3CodeBundleSync.EndMarker}\n";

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
}
