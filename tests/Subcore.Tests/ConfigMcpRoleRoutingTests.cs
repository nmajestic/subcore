using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[Platform("Linux")]
public class ConfigMcpRoleRoutingTests
{
    private FakeGame _game = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;
    private HostEnvironment _host = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _modsDir = Directory.CreateDirectory(Path.Combine(_game.Folder, "Mods")).FullName;
        _projectsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "projects")).FullName;
        _host = new HostEnvironment(_game.Temp, name => name switch
        {
            "XDG_CONFIG_HOME" => Path.Combine(_game.Temp, "config"),
            "APPDATA" => Path.Combine(_game.Temp, "config"),
            "LOCALAPPDATA" => Path.Combine(_game.Temp, "config"),
            "XDG_CACHE_HOME" => _game.Temp,
            "XDG_RUNTIME_DIR" => _game.Temp,
            "SUBCORE_GAME_DIR" => _game.Folder,
            "SUBCORE_MODS_DIR" => _modsDir,
            "SUBCORE_PROJECTS_DIR" => _projectsDir,
            _ => null,
        });
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [Test]
    public void Get_with_default_config_returns_unresolved_built_in_roles()
    {
        var tool = CreateConfigTool();

        using var doc = JsonDocument.Parse(tool.Config(action: "get"));
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("action").GetString(), Is.EqualTo("get"));

            var models = root.GetProperty("models");
            Assert.That(models.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(models.GetProperty("aliases").EnumerateObject().Count(), Is.EqualTo(0));

            var roles = models.GetProperty("roles").EnumerateArray().ToList();
            Assert.That(roles, Has.Count.EqualTo(BuiltInRoles.All.Count));
            Assert.That(
                roles.Select(r => r.GetProperty("role").GetString()),
                Is.EqualTo(BuiltInRoles.All.Select(r => r.Name)));

            foreach (var role in roles)
            {
                Assert.That(role.GetProperty("is_built_in").GetBoolean(), Is.True);
                Assert.That(role.GetProperty("source").GetString(), Is.EqualTo("inherit"));
                Assert.That(role.GetProperty("target").ValueKind, Is.EqualTo(JsonValueKind.Null));
                Assert.That(role.GetProperty("fallback").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }

            var architect = roles.Single(r => r.GetProperty("role").GetString() == "architect");
            Assert.That(architect.GetProperty("read_only").GetBoolean(), Is.True);
        }
    }

    [Test]
    public void Get_with_configured_models_resolves_aliases_roles_fallbacks_and_custom_roles()
    {
        var configFile = SubcoreConfig.FilePath(_host);
        new SubcoreConfig
        {
            GameDir = _game.Folder,
            ModsDir = _modsDir,
            ProjectsDir = _projectsDir,
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
                {
                    ["fast_codex"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4-mini",
                        Tier = "fast",
                        Effort = "low",
                    },
                    ["deep_claude"] = new()
                    {
                        Provider = "claude",
                        Model = "claude-opus-4-6",
                        Tier = "deep",
                        Effort = "high",
                    },
                },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new()
                    {
                        Use = "deep_claude",
                        Fallback = new RoleFallbackConfig { Use = "fast_codex" },
                    },
                    ["implementer"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4",
                        Tier = "balanced",
                        Effort = "medium",
                        Fallback = new RoleFallbackConfig
                        {
                            Provider = "claude",
                            Model = "claude-sonnet-4-6",
                            Tier = "balanced",
                            Effort = "medium",
                        },
                    },
                    ["custom_auditor"] = new()
                    {
                        Use = "fast_codex",
                        ReadOnly = true,
                    },
                },
            },
        }.Save(configFile);

        var tool = CreateConfigTool();

        using var doc = JsonDocument.Parse(tool.Config(action: "get"));
        var root = doc.RootElement;
        var models = root.GetProperty("models");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(models.GetProperty("enabled").GetBoolean(), Is.True);

            var aliases = models.GetProperty("aliases");
            Assert.That(aliases.GetProperty("fast_codex").GetProperty("provider").GetString(), Is.EqualTo("codex"));
            Assert.That(aliases.GetProperty("fast_codex").GetProperty("model").GetString(), Is.EqualTo("gpt-5.4-mini"));
            Assert.That(aliases.GetProperty("fast_codex").GetProperty("tier").GetString(), Is.EqualTo("fast"));
            Assert.That(aliases.GetProperty("fast_codex").GetProperty("effort").GetString(), Is.EqualTo("low"));
            Assert.That(aliases.GetProperty("deep_claude").GetProperty("provider").GetString(), Is.EqualTo("claude"));
            Assert.That(aliases.GetProperty("deep_claude").GetProperty("model").GetString(), Is.EqualTo("claude-opus-4-6"));

            var roles = models.GetProperty("roles").EnumerateArray().ToDictionary(r => r.GetProperty("role").GetString()!, StringComparer.Ordinal);
            Assert.That(roles, Has.Count.EqualTo(BuiltInRoles.All.Count + 1));

            var architect = roles["architect"];
            Assert.That(architect.GetProperty("is_built_in").GetBoolean(), Is.True);
            Assert.That(architect.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(architect.GetProperty("source").GetString(), Is.EqualTo("global"));
            Assert.That(architect.GetProperty("target").GetProperty("provider").GetString(), Is.EqualTo("claude"));
            Assert.That(architect.GetProperty("target").GetProperty("model").GetString(), Is.EqualTo("claude-opus-4-6"));
            Assert.That(architect.GetProperty("target").GetProperty("tier").GetString(), Is.EqualTo("deep"));
            Assert.That(architect.GetProperty("target").GetProperty("effort").GetString(), Is.EqualTo("high"));
            Assert.That(architect.GetProperty("target").GetProperty("alias").GetString(), Is.EqualTo("deep_claude"));
            Assert.That(architect.GetProperty("fallback").GetProperty("provider").GetString(), Is.EqualTo("codex"));
            Assert.That(architect.GetProperty("fallback").GetProperty("model").GetString(), Is.EqualTo("gpt-5.4-mini"));
            Assert.That(architect.GetProperty("fallback").GetProperty("tier").GetString(), Is.EqualTo("fast"));
            Assert.That(architect.GetProperty("fallback").GetProperty("effort").GetString(), Is.EqualTo("low"));
            Assert.That(architect.GetProperty("fallback").GetProperty("alias").GetString(), Is.EqualTo("fast_codex"));

            var implementer = roles["implementer"];
            Assert.That(implementer.GetProperty("is_built_in").GetBoolean(), Is.True);
            Assert.That(implementer.GetProperty("read_only").GetBoolean(), Is.False);
            Assert.That(implementer.GetProperty("source").GetString(), Is.EqualTo("global"));
            Assert.That(implementer.GetProperty("target").GetProperty("provider").GetString(), Is.EqualTo("codex"));
            Assert.That(implementer.GetProperty("target").GetProperty("model").GetString(), Is.EqualTo("gpt-5.4"));
            Assert.That(implementer.GetProperty("target").GetProperty("tier").GetString(), Is.EqualTo("balanced"));
            Assert.That(implementer.GetProperty("target").GetProperty("effort").GetString(), Is.EqualTo("medium"));
            Assert.That(implementer.GetProperty("target").GetProperty("alias").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(implementer.GetProperty("fallback").GetProperty("provider").GetString(), Is.EqualTo("claude"));
            Assert.That(implementer.GetProperty("fallback").GetProperty("model").GetString(), Is.EqualTo("claude-sonnet-4-6"));
            Assert.That(implementer.GetProperty("fallback").GetProperty("tier").GetString(), Is.EqualTo("balanced"));
            Assert.That(implementer.GetProperty("fallback").GetProperty("effort").GetString(), Is.EqualTo("medium"));
            Assert.That(implementer.GetProperty("fallback").GetProperty("alias").ValueKind, Is.EqualTo(JsonValueKind.Null));

            var custom = roles["custom_auditor"];
            Assert.That(custom.GetProperty("is_built_in").GetBoolean(), Is.False);
            Assert.That(custom.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(custom.GetProperty("source").GetString(), Is.EqualTo("global"));
            Assert.That(custom.GetProperty("target").GetProperty("provider").GetString(), Is.EqualTo("codex"));
            Assert.That(custom.GetProperty("target").GetProperty("model").GetString(), Is.EqualTo("gpt-5.4-mini"));
            Assert.That(custom.GetProperty("target").GetProperty("alias").GetString(), Is.EqualTo("fast_codex"));
            Assert.That(custom.GetProperty("fallback").ValueKind, Is.EqualTo(JsonValueKind.Null));

            var reviewer = roles["reviewer"];
            Assert.That(reviewer.GetProperty("source").GetString(), Is.EqualTo("inherit"));
            Assert.That(reviewer.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(reviewer.GetProperty("target").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
    }

    [Test]
    public void Set_preserves_existing_models_untouched_on_disk_and_in_response()
    {
        var configFile = SubcoreConfig.FilePath(_host);
        var originalModels = new ModelsConfig
        {
            Enabled = true,
            Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
            {
                ["fast"] = new() { Provider = "codex", Model = "gpt-5.4-mini", Tier = "fast", Effort = "low" },
            },
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Use = "fast" },
                ["custom_role"] = new() { Provider = "claude", Model = "claude-sonnet-4-6", ReadOnly = true },
            },
        };

        new SubcoreConfig
        {
            GameDir = _game.Folder,
            ModsDir = _modsDir,
            ProjectsDir = _projectsDir,
            Models = originalModels,
        }.Save(configFile);

        var tool = CreateConfigTool();
        using var doc = JsonDocument.Parse(tool.Config(
            action: "set",
            profile_name: "smoke",
            profile_mods: ["ludeon.rimworld"]));
        var root = doc.RootElement;

        var reloaded = SubcoreConfig.Load(configFile);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("action").GetString(), Is.EqualTo("set"));
            Assert.That(root.GetProperty("profiles").TryGetProperty("smoke", out _), Is.True);

            var responseModels = root.GetProperty("models");
            Assert.That(responseModels.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(responseModels.GetProperty("aliases").TryGetProperty("fast", out _), Is.True);

            var responseRoles = responseModels.GetProperty("roles").EnumerateArray().ToDictionary(r => r.GetProperty("role").GetString()!, StringComparer.Ordinal);
            Assert.That(responseRoles["architect"].GetProperty("source").GetString(), Is.EqualTo("global"));
            Assert.That(responseRoles["custom_role"].GetProperty("source").GetString(), Is.EqualTo("global"));

            Assert.That(reloaded.Models, Is.Not.Null);
            Assert.That(reloaded.Models!.Enabled, Is.True);
            Assert.That(reloaded.Models.Aliases.Keys, Is.EquivalentTo(new[] { "fast" }));
            Assert.That(reloaded.Models.Aliases["fast"], Is.EqualTo(originalModels.Aliases["fast"]));
            Assert.That(reloaded.Models.Roles.Keys, Is.EquivalentTo(new[] { "architect", "custom_role" }));
            Assert.That(reloaded.Models.Roles["architect"], Is.EqualTo(originalModels.Roles["architect"]));
            Assert.That(reloaded.Models.Roles["custom_role"], Is.EqualTo(originalModels.Roles["custom_role"]));
        }
    }

    [Test]
    public async Task Live_mcp_stdio_schema_budget_and_config_parameters_unchanged()
    {
        await using var client = await ConnectAsync();

        var tools = (await client.ListToolsAsync()).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        var toolsArrayBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool)));
        var instructionsBytes = Encoding.UTF8.GetByteCount(client.ServerInstructions ?? "");

        var configTool = tools.Single(t => t.Name == "subcore_config");
        var paramNames = configTool.ProtocolTool.InputSchema
            .GetProperty("properties")
            .EnumerateObject()
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        var result = await client.CallToolAsync("subcore_config", new Dictionary<string, object?> { ["action"] = "get" });
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(toolsArrayBytes, Is.LessThan(14500));
            Assert.That(instructionsBytes, Is.LessThan(1400));
            Assert.That(paramNames, Is.EqualTo(new[]
            {
                "action",
                "game_dir",
                "mods_dir",
                "profile_mods",
                "profile_name",
                "projects_dir",
                "remove_profile",
            }));
            Assert.That(doc.RootElement.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(doc.RootElement.GetProperty("models").GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(doc.RootElement.GetProperty("models").GetProperty("roles").GetArrayLength(), Is.EqualTo(BuiltInRoles.All.Count));
        }
    }

    [Test]
    public async Task Live_mcp_config_get_reads_updated_parallel_without_restart_when_routing_is_off()
    {
        await using var client = await ConnectAsync();

        var beforeResult = await client.CallToolAsync("subcore_config", new Dictionary<string, object?> { ["action"] = "get" });
        using var beforeDoc = JsonDocument.Parse(beforeResult.Content.OfType<TextContentBlock>().Single().Text);
        var beforeModels = beforeDoc.RootElement.GetProperty("models");
        Assert.That(beforeModels.GetProperty("enabled").GetBoolean(), Is.False);
        Assert.That(beforeModels.GetProperty("parallel").GetProperty("enabled").GetBoolean(), Is.False);

        var configFile = SubcoreConfig.FilePath(_host);
        new SubcoreConfig
        {
            GameDir = _game.Folder,
            ModsDir = _modsDir,
            ProjectsDir = _projectsDir,
            Models = new ModelsConfig
            {
                Enabled = false,
                Parallel = new ParallelConfig { Enabled = true, MaxAgents = 7 },
            },
        }.Save(configFile);

        var afterResult = await client.CallToolAsync("subcore_config", new Dictionary<string, object?> { ["action"] = "get" });
        using var afterDoc = JsonDocument.Parse(afterResult.Content.OfType<TextContentBlock>().Single().Text);
        var afterModels = afterDoc.RootElement.GetProperty("models");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(afterModels.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(afterModels.GetProperty("parallel").GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(afterModels.GetProperty("parallel").GetProperty("max_agents").GetInt32(), Is.EqualTo(7));
        }
    }

    private ConfigTool CreateConfigTool() => new(_host);

    private Task<McpClient> ConnectAsync()
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = _game.Temp,
                ["XDG_CONFIG_HOME"] = Path.Combine(_game.Temp, "config"),
                ["XDG_CACHE_HOME"] = _game.Temp,
                ["XDG_RUNTIME_DIR"] = _game.Temp,
                ["SUBCORE_GAME_DIR"] = _game.Folder,
                ["SUBCORE_MODS_DIR"] = _modsDir,
                ["SUBCORE_PROJECTS_DIR"] = _projectsDir,
            },
        });
        return McpClient.CreateAsync(transport);
    }
}
