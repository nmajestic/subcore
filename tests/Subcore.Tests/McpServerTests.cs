using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Mods;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[Platform("Linux")]
public class McpServerTests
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
    public async Task Server_lists_subcore_status_tool_with_readonly_annotations()
    {
        await using var client = await ConnectAsync();

        Assert.That(client.ServerInfo, Is.Not.Null);
        Assert.That(client.ServerInfo!.Name, Is.EqualTo("subcore"));
        Assert.That(client.ServerInfo.Version, Is.EqualTo(SubcoreVersion.Current));

        var tools = await client.ListToolsAsync();
        var statusTool = tools.SingleOrDefault(t => t.Name == "subcore_status");

        Assert.That(statusTool, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(statusTool!.ProtocolTool.Annotations?.ReadOnlyHint, Is.True);
            Assert.That(statusTool.ProtocolTool.Annotations?.DestructiveHint, Is.False);
            Assert.That(statusTool.ProtocolTool.Annotations?.IdempotentHint, Is.True);
        }
    }

    [Test]
    public async Task Subcore_status_returns_detected_paths_and_running_game_state()
    {
        await using var client = await ConnectAsync();

        var result = await client.CallToolAsync("subcore_status");
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;

        var logPath = Path.Combine(_game.Temp, "subcore", "mcp.log");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("version").GetString(), Is.EqualTo(SubcoreVersion.Current));
            Assert.That(root.GetProperty("game").GetProperty("path").GetString(), Is.EqualTo(_game.Folder));
            Assert.That(root.GetProperty("game").GetProperty("version").GetString(), Is.EqualTo("1.7.5028 rev893"));
            Assert.That(root.GetProperty("mods").GetProperty("path").GetString(), Is.EqualTo(_modsDir));
            Assert.That(root.GetProperty("projects").GetProperty("path").GetString(), Is.EqualTo(_projectsDir));
            Assert.That(root.GetProperty("game_running").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("running_games").GetArrayLength(), Is.Zero);
            Assert.That(File.Exists(logPath), Is.True);
            Assert.That(new FileInfo(logPath).Length, Is.GreaterThan(0));
        }
    }

    [Test]
    public async Task Subcore_status_reports_running_test_game()
    {
        _game.WriteMod("game/Mods/test.mod");
        _game.Does(FakeGame.Ready);
        var mod = ModRepo.Open(_game.WriteMod("projects/repo"));
        var config = new SubcoreConfig();
        var paths = new PathResolver(
            _game.Host,
            config,
            new PathOverrides(GameDir: _game.Folder, ModsDir: _modsDir, ProjectsDir: _projectsDir));
        var launched = new GameLauncher(_game.Host, config, paths, _ => { }).Launch(mod, new LaunchOptions(), CancellationToken.None);

        await using var client = await ConnectAsync();
        var result = await client.CallToolAsync("subcore_status");
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("game_running").GetBoolean(), Is.True);
            var running = root.GetProperty("running_games");
            Assert.That(running.GetArrayLength(), Is.EqualTo(1));
            var entry = running[0];
            Assert.That(entry.GetProperty("profile").GetString(), Is.EqualTo(launched.Profile.Name));
            Assert.That(entry.GetProperty("pid").GetInt32(), Is.EqualTo(launched.Pid));
            Assert.That(entry.GetProperty("mod").GetString(), Is.EqualTo("test.mod"));
            Assert.That(entry.GetProperty("log").GetString(), Is.EqualTo(launched.Profile.PlayerLog));
        }
    }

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
