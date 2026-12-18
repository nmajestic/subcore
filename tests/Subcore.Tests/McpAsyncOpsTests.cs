using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;
using Subcore.Mcp;

namespace Subcore.Tests;

public class McpAsyncOpsTests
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
    public async Task Launch_returns_op_id_immediately_and_status_wait_seconds_blocks_until_ready()
    {
        _game.WriteMod("game/Mods/test.mod");
        var modDir = _game.WriteMod("projects/repo");
        _game.Does("""
            sleep 0.3
            log 01.000 "[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod"
            log 04.500 "[Subcore Link] menu-ready"
            exec sleep 60
            """);

        await using var client = await ConnectAsync();

        var start = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "launch",
            ["mod"] = modDir,
            ["no_map"] = true,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(start.GetProperty("ok").GetBoolean(), Is.True, start.ToString());
            Assert.That(start.GetProperty("action").GetString(), Is.EqualTo("launch"));
            Assert.That(start.GetProperty("done").GetBoolean(), Is.False);
            Assert.That(start.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Loading));
        }

        var opId = start.GetProperty("op_id").GetString()!;
        Assert.That(opId, Is.Not.Empty);

        var status = await CallJsonAsync(client, "subcore_status", new Dictionary<string, object?>
        {
            ["op_id"] = opId,
            ["wait_seconds"] = 15,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.GetProperty("ok").GetBoolean(), Is.True, status.ToString());
            Assert.That(status.GetProperty("done").GetBoolean(), Is.True);
            Assert.That(status.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Ready));
            Assert.That(status.GetProperty("pid").GetInt32(), Is.GreaterThan(0));
            Assert.That(status.GetProperty("summary").GetString(), Does.Contain("ready:"));
            var result = status.GetProperty("result");
            Assert.That(result.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(result.GetProperty("pid").GetInt32(), Is.EqualTo(status.GetProperty("pid").GetInt32()));
        }
    }

    [Test]
    public async Task Csharp_deploy_runs_in_background_and_completes_via_status()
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

        var start = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "deploy",
            ["mod"] = modDir,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(start.GetProperty("ok").GetBoolean(), Is.True, start.ToString());
            Assert.That(start.GetProperty("action").GetString(), Is.EqualTo("deploy"));
            Assert.That(start.GetProperty("done").GetBoolean(), Is.False);
            Assert.That(start.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Building));
        }

        var opId = start.GetProperty("op_id").GetString()!;
        JsonElement status = default;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            status = await CallJsonAsync(client, "subcore_status", new Dictionary<string, object?>
            {
                ["op_id"] = opId,
                ["wait_seconds"] = 15,
            });
            if (status.GetProperty("done").GetBoolean())
                break;
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.GetProperty("done").GetBoolean(), Is.True, status.ToString());
            Assert.That(status.GetProperty("ok").GetBoolean(), Is.True, status.ToString());
            Assert.That(status.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Ready));
            Assert.That(status.GetProperty("result").GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(ModCatalog.Load(_game.Folder).Find("test.csmod"), Is.Not.Null);
        }
    }

    [Test]
    public async Task Session_persists_active_game_and_operation_across_mcp_server_restart()
    {
        _game.WriteMod("game/Mods/test.mod");
        var modDir = _game.WriteMod("projects/repo");
        _game.Does(FakeGame.Ready);

        string opId;
        int pid;
        await using (var client1 = await ConnectAsync())
        {
            var start = await CallJsonAsync(client1, "subcore_dev", new Dictionary<string, object?>
            {
                ["action"] = "launch",
                ["mod"] = modDir,
                ["no_map"] = true,
            });
            opId = start.GetProperty("op_id").GetString()!;

            var opDone = await CallJsonAsync(client1, "subcore_status", new Dictionary<string, object?>
            {
                ["op_id"] = opId,
                ["wait_seconds"] = 15,
            });
            Assert.That(opDone.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Ready));
            pid = opDone.GetProperty("pid").GetInt32();
        }

        var sessionPath = Path.Combine(_game.Host.SubcoreRuntimeDir, "session.json");
        Assert.That(File.Exists(sessionPath), Is.True);

        await using var client2 = await ConnectAsync();
        var overall = await CallJsonAsync(client2, "subcore_status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(overall.GetProperty("game_running").GetBoolean(), Is.True, overall.ToString());
            var activeGame = overall.GetProperty("active_game");
            Assert.That(activeGame.GetProperty("pid").GetInt32(), Is.EqualTo(pid));
            Assert.That(activeGame.GetProperty("mod").GetString(), Is.EqualTo("test.mod"));
        }

        var opStatus = await CallJsonAsync(client2, "subcore_status", new Dictionary<string, object?>
        {
            ["op_id"] = opId,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(opStatus.GetProperty("done").GetBoolean(), Is.True, opStatus.ToString());
            Assert.That(opStatus.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Ready));
            Assert.That(opStatus.GetProperty("pid").GetInt32(), Is.EqualTo(pid));
        }
    }

    [Test]
    public async Task Two_simultaneous_mcp_servers_enforce_single_test_game()
    {
        _game.Write("config/subcore/config.json", """{ "profiles": { "second": {} } }""");
        _game.WriteMod("game/Mods/test.mod");
        var modDir = _game.WriteMod("projects/repo");
        _game.Does(FakeGame.Ready);

        await using var client1 = await ConnectAsync();
        await using var client2 = await ConnectAsync();

        var start1 = await CallJsonAsync(client1, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "launch",
            ["mod"] = modDir,
            ["no_map"] = true,
        });
        var opId1 = start1.GetProperty("op_id").GetString()!;
        var ready1 = await CallJsonAsync(client1, "subcore_status", new Dictionary<string, object?>
        {
            ["op_id"] = opId1,
            ["wait_seconds"] = 15,
        });
        Assert.That(ready1.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Ready));

        var start2 = await CallJsonAsync(client2, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "launch",
            ["mod"] = modDir,
            ["profile"] = "second",
            ["no_map"] = true,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(start2.GetProperty("ok").GetBoolean(), Is.False, start2.ToString());
            Assert.That(start2.GetProperty("error").GetString(), Does.Contain("already running"));
            Assert.That(start2.GetProperty("hint").GetString(), Does.Contain("loop"));
        }

        var stop = await CallJsonAsync(client2, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "stop",
        });
        Assert.That(stop.GetProperty("ok").GetBoolean(), Is.True, stop.ToString());
    }

    [Test]
    public async Task Cli_launch_and_stop_sync_with_shared_session_file()
    {
        _game.WriteMod("game/Mods/test.mod");
        var modDir = _game.WriteMod("projects/repo");
        _game.Does(FakeGame.Ready);

        var (launchExit, launchOut) = Cli.Run(
            _game.Temp,
            "launch",
            "--no-map",
            "--game-dir",
            _game.Folder,
            "--mods-dir",
            _modsDir,
            modDir);
        Assert.That(launchExit, Is.EqualTo(0), launchOut);

        var store = new RuntimeSessionStore(_game.Host);
        var active = store.ActiveGame();
        Assert.That(active, Is.Not.Null);
        Assert.That(active!.Mod, Is.EqualTo("test.mod"));

        await using var client = await ConnectAsync();
        var status = await CallJsonAsync(client, "subcore_status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.GetProperty("game_running").GetBoolean(), Is.True, status.ToString());
            Assert.That(status.GetProperty("active_game").GetProperty("pid").GetInt32(), Is.EqualTo(active.Pid));
        }

        var (stopExit, stopOut) = Cli.Run(_game.Temp, "stop");
        Assert.That(stopExit, Is.EqualTo(0), stopOut);
        Assert.That(store.ActiveGame(), Is.Null);

        var afterStop = await CallJsonAsync(client, "subcore_status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterStop.GetProperty("game_running").GetBoolean(), Is.False, afterStop.ToString());
            Assert.That(afterStop.GetProperty("active_game").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
    }

    [Test]
    public void BackgroundOperations_rejects_start_after_dispose()
    {
        var modRepo = ModRepo.Open(_game.WriteMod("projects/disposed-test"));
        var store = new RuntimeSessionStore(_game.Host);
        var ops = new BackgroundOperations(_game.Host, store, new NoOpIndexProvider());
        ops.Dispose();

        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<ObjectDisposedException>(() => ops.StartIndex("after-dispose", includeMods: false));
            Assert.Throws<ObjectDisposedException>(() => ops.StartLaunch(
                modRepo, "default", noMap: true, strict: false, restart: false, showWindow: false, timeoutSeconds: 10));
            Assert.Throws<ObjectDisposedException>(() => ops.StartDeploy(
                modRepo, "default", launch: false, noBuild: true, noTest: true, takeover: false, gameRefs: false, noMap: true, strict: false, showWindow: false, timeoutSeconds: 10));
        }
    }

    private sealed class NoOpIndexProvider : ISourceIndexProvider
    {
        public SourceIndexHandle EnsureReady(string? buildKey = null, bool includeMods = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public bool IsBuildIndexed(string? buildKey = null) => false;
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
