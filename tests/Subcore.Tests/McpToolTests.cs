using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Mcp;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

public class McpToolTests
{
    private FakeGame _game = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _modsDir = Directory.CreateDirectory(Path.Combine(_game.Folder, "Mods")).FullName;
        _projectsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "projects")).FullName;
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [Test]
    public async Task Tools_and_prompts_have_exact_names_no_dashes_and_accurate_annotations()
    {
        await using var client = await ConnectAsync();

        var tools = (await client.ListToolsAsync()).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        Assert.That(tools.Select(t => t.Name), Is.EqualTo(new[]
        {
            "subcore_capture",
            "subcore_config",
            "subcore_def",
            "subcore_dev",
            "subcore_diff",
            "subcore_harmony",
            "subcore_link_act",
            "subcore_link_read",
            "subcore_log",
            "subcore_project",
            "subcore_scenario",
            "subcore_src",
            "subcore_status",
            "subcore_verify",
        }));

        foreach (var tool in tools)
        {
            Assert.That(tool.Name, Does.Not.Contain("-"));
            if (tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var props))
            {
                foreach (var prop in props.EnumerateObject())
                    Assert.That(prop.Name, Does.Not.Contain("-"), $"Tool {tool.Name} param {prop.Name} contains a dash.");
            }
        }

        var byName = tools.ToDictionary(t => t.Name);
        using (Assert.EnterMultipleScope())
        {
            AssertAnnotations(byName["subcore_capture"], readOnly: false, destructive: false, idempotent: false);
            AssertAnnotations(byName["subcore_config"], readOnly: false, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_def"], readOnly: true, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_dev"], readOnly: false, destructive: true, idempotent: false);
            AssertAnnotations(byName["subcore_diff"], readOnly: true, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_harmony"], readOnly: true, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_link_act"], readOnly: false, destructive: true, idempotent: false);
            AssertAnnotations(byName["subcore_link_read"], readOnly: false, destructive: false, idempotent: false);
            AssertAnnotations(byName["subcore_log"], readOnly: true, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_project"], readOnly: false, destructive: true, idempotent: false);
            AssertAnnotations(byName["subcore_scenario"], readOnly: false, destructive: false, idempotent: false);
            AssertAnnotations(byName["subcore_src"], readOnly: true, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_status"], readOnly: true, destructive: false, idempotent: true);
            AssertAnnotations(byName["subcore_verify"], readOnly: true, destructive: false, idempotent: true);
        }

        var prompts = (await client.ListPromptsAsync()).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        Assert.That(prompts.Select(p => p.Name), Is.EqualTo(new[]
        {
            "adopt",
            "docs",
            "migrate",
            "new",
            "publish",
            "scenario",
            "test",
            "tutorial",
        }));
        foreach (var prompt in prompts)
        {
            Assert.That(prompt.Name, Does.Not.Contain("-"));
            if (prompt.ProtocolPrompt.Arguments is { } args)
            {
                foreach (var arg in args)
                    Assert.That(arg.Name, Does.Not.Contain("-"));
            }
        }

        var promptResult = await client.GetPromptAsync("test");
        Assert.That(promptResult.Messages, Is.Not.Empty);

        Assert.That(client.ServerInstructions, Does.Contain("loop"));
        Assert.That(client.ServerInstructions, Does.Contain("subcore_log"));
    }

    [Test]
    public async Task Schema_and_instructions_stay_within_token_budget()
    {
        await using var client = await ConnectAsync();

        var tools = (await client.ListToolsAsync()).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        var prompts = (await client.ListPromptsAsync()).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();

        var totalToolsBytes = 0;
        foreach (var tool in tools)
        {
            var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(tool.ProtocolTool));
            totalToolsBytes += bytes;
            TestContext.Out.WriteLine($"Tool {tool.Name}: {bytes} bytes (~{(bytes + 3) / 4} tokens)");
        }

        var toolsArrayBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool)));
        var promptsBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(prompts.Select(p => p.ProtocolPrompt)));
        var instructionsBytes = Encoding.UTF8.GetByteCount(client.ServerInstructions ?? "");
        var totalBytes = toolsArrayBytes + promptsBytes + instructionsBytes;

        TestContext.Out.WriteLine($"Tools array total: {toolsArrayBytes} bytes (~{(toolsArrayBytes + 3) / 4} tokens) [sum of individual={totalToolsBytes}]");
        TestContext.Out.WriteLine($"Prompts array total: {promptsBytes} bytes (~{(promptsBytes + 3) / 4} tokens)");
        TestContext.Out.WriteLine($"Instructions: {instructionsBytes} bytes (~{(instructionsBytes + 3) / 4} tokens)");
        TestContext.Out.WriteLine($"Combined total: {totalBytes} bytes (~{(totalBytes + 3) / 4} tokens)");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(toolsArrayBytes, Is.LessThan(TokenBudgetTests.McpToolsMaxBytes));
            Assert.That(instructionsBytes, Is.LessThan(1400));
        }
    }

    [Test]
    public async Task Dev_loop_runs_build_check_deploy_modlist_launch_log_and_stop()
    {
        var modDir = _game.WriteMod("projects/repo");
        _game.Does("""
            log 01.000 "[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod"
            log 04.500 "[Subcore Link] menu-ready"
            log 05.100 "[test.mod] Broken def" Verse ERROR
            log 05.200 "[test.mod] Minor warning" Verse WARN
            log 12.300 "[Subcore Link] map-ready"
            exec sleep 60
            """);

        await using var client = await ConnectAsync();

        var check = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "check",
            ["mod"] = modDir,
        });
        Assert.That(check.GetProperty("ok").GetBoolean(), Is.True, check.ToString());

        var deployStart = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "deploy",
            ["mod"] = modDir,
            ["launch"] = true,
            ["no_map"] = true,
        });
        Assert.That(deployStart.GetProperty("ok").GetBoolean(), Is.True, deployStart.ToString());
        Assert.That(deployStart.GetProperty("done").GetBoolean(), Is.False, deployStart.ToString());
        var opId = deployStart.GetProperty("op_id").GetString();
        Assert.That(opId, Is.Not.Null.And.Not.Empty);

        var opStatus = await CallJsonAsync(client, "subcore_status", new Dictionary<string, object?>
        {
            ["op_id"] = opId,
            ["wait_seconds"] = 15,
        });
        Assert.That(opStatus.GetProperty("done").GetBoolean(), Is.True, opStatus.ToString());
        Assert.That(opStatus.GetProperty("state").GetString(), Is.EqualTo("ready"), opStatus.ToString());
        var deploy = opStatus.GetProperty("result");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(deploy.GetProperty("ok").GetBoolean(), Is.False, deploy.ToString());
            Assert.That(deploy.GetProperty("launch").GetProperty("pid").GetInt32(), Is.GreaterThan(0));
            Assert.That(deploy.GetProperty("log").GetProperty("counts").GetProperty("tested_mod").GetProperty("errors").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }

        var modlist = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "modlist",
            ["mod"] = modDir,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(modlist.GetProperty("ok").GetBoolean(), Is.True, modlist.ToString());
            Assert.That(modlist.GetProperty("active_mods").GetArrayLength(), Is.GreaterThanOrEqualTo(2));
        }

        var logSummary = await CallJsonAsync(client, "subcore_log");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(logSummary.GetProperty("ok").GetBoolean(), Is.False, logSummary.ToString());
            Assert.That(logSummary.GetProperty("items").GetArrayLength(), Is.GreaterThanOrEqualTo(1));
        }

        var logDetail = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
        {
            ["entry_id"] = 1,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(logDetail.GetProperty("ok").GetBoolean(), Is.False, logDetail.ToString());
            Assert.That(logDetail.GetProperty("item").GetProperty("number").GetInt32(), Is.EqualTo(1));
            Assert.That(logDetail.GetProperty("item").GetProperty("message").GetString(), Does.Contain("Broken def"));
        }

        var stop = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "stop",
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(stop.GetProperty("ok").GetBoolean(), Is.True, stop.ToString());
            Assert.That(stop.GetProperty("games").GetArrayLength(), Is.EqualTo(1));
        }

        var status = await CallJsonAsync(client, "subcore_status");
        Assert.That(status.GetProperty("game_running").GetBoolean(), Is.False);
    }

    [Test]
    public async Task Dev_tool_builds_and_tests_csharp_mod_without_polluting_stdout()
    {
        var modDir = _game.WriteMod("projects/csmod", "test.csmod");
        _game.Write("projects/csmod/Source/Mod.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        _game.Write("projects/csmod/Source/Hello.cs", """
            namespace CsMod;

            public static class Hello
            {
                public static int Value() => 42;
            }
            """);

        await using var client = await ConnectAsync();

        var build = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "build",
            ["mod"] = modDir,
        });
        Assert.That(build.GetProperty("ok").GetBoolean(), Is.True, build.ToString());

        var test = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "test",
            ["mod"] = modDir,
        });
        Assert.That(test.GetProperty("ok").GetBoolean(), Is.True, test.ToString());
    }

    [Test]
    public async Task Config_tool_reads_updates_profiles_and_clears_paths()
    {
        await using var client = await ConnectAsync();

        var initial = await CallJsonAsync(client, "subcore_config", new Dictionary<string, object?>
        {
            ["action"] = "get",
        });
        Assert.That(initial.GetProperty("ok").GetBoolean(), Is.True, initial.ToString());

        var updated = await CallJsonAsync(client, "subcore_config", new Dictionary<string, object?>
        {
            ["action"] = "set",
            ["profile_name"] = "with-lib",
            ["profile_mods"] = new[] { "author.lib" },
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(updated.GetProperty("ok").GetBoolean(), Is.True, updated.ToString());
            Assert.That(
                updated.GetProperty("profiles").GetProperty("with-lib").GetProperty("mods")[0].GetString(),
                Is.EqualTo("author.lib"));
        }

        var configPath = Path.Combine(_game.Temp, "config", "subcore", "config.json");
        Assert.That(File.Exists(configPath), Is.True);
        var loaded = SubcoreConfig.Load(configPath);
        Assert.That(loaded.Profiles["with-lib"].Mods, Is.EqualTo(new[] { "author.lib" }));

        var afterGet = await CallJsonAsync(client, "subcore_config", new Dictionary<string, object?>
        {
            ["action"] = "get",
        });
        Assert.That(afterGet.GetProperty("profiles").TryGetProperty("with-lib", out _), Is.True);

        var removed = await CallJsonAsync(client, "subcore_config", new Dictionary<string, object?>
        {
            ["action"] = "set",
            ["profile_name"] = "with-lib",
            ["remove_profile"] = true,
        });
        Assert.That(removed.GetProperty("profiles").TryGetProperty("with-lib", out _), Is.False);
    }

    [Test]
    public async Task Errors_are_single_line_with_skill_hint()
    {
        var undeployedMod = _game.WriteMod("projects/undeployed", "undeployed.mod");
        await using var client = await ConnectAsync();

        var bogus = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "bogus",
        });
        AssertSingleLineErrorWithLoopHint(bogus);

        var notDeployed = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "launch",
            ["mod"] = undeployedMod,
        });
        AssertSingleLineErrorWithLoopHint(notDeployed);

        var missingLog = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
        {
            ["profile"] = "missing_run",
        });
        AssertSingleLineErrorWithLoopHint(missingLog);
    }

    [Test]
    public async Task Status_tool_returns_structured_loop_error_when_session_store_throws_expected_exception()
    {
        var runtimeDir = _game.Host.SubcoreRuntimeDir;
        if (Directory.Exists(runtimeDir))
            Directory.Delete(runtimeDir, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(runtimeDir)!);
        File.WriteAllText(runtimeDir, "not a directory");

        var store = new RuntimeSessionStore(_game.Host);
        using var ops = new BackgroundOperations(_game.Host, store, new NoOpIndexProvider());
        var tool = new StatusTool(_game.Host, store, ops);

        var json = await tool.Status();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        AssertSingleLineErrorWithLoopHint(root);
        Assert.That(root.GetProperty("action").GetString(), Is.EqualTo("status"));
    }

    private sealed class NoOpIndexProvider : ISourceIndexProvider
    {
        public SourceIndexHandle EnsureReady(string? buildKey = null, bool includeMods = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public bool IsBuildIndexed(string? buildKey = null) => false;
    }

    private static void AssertAnnotations(McpClientTool tool, bool readOnly, bool destructive, bool idempotent)
    {
        Assert.That(tool.ProtocolTool.Annotations?.ReadOnlyHint, Is.EqualTo(readOnly), tool.Name);
        Assert.That(tool.ProtocolTool.Annotations?.DestructiveHint, Is.EqualTo(destructive), tool.Name);
        Assert.That(tool.ProtocolTool.Annotations?.IdempotentHint, Is.EqualTo(idempotent), tool.Name);
    }

    private static void AssertSingleLineErrorWithLoopHint(JsonElement root)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False, root.ToString());
            var error = root.GetProperty("error").GetString() ?? "";
            Assert.That(error, Is.Not.Empty);
            Assert.That(error, Does.Not.Contain("\n"));
            Assert.That(error, Does.Not.Contain("\r"));
            Assert.That(root.GetProperty("hint").GetString(), Does.Contain("loop"));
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

    private Task<McpClient> ConnectAsync()
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = _game.McpEnvironment(_modsDir, _projectsDir),
        });
        return McpClient.CreateAsync(transport);
    }
}
