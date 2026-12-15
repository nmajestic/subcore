using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[Platform("Linux")]
public class LinkClientTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-link-client-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public void CreateSocketPath_enforces_length_limit_and_user_only_directory_permissions()
    {
        var shortHost = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var shortPath = LinkSocketPaths.CreateSocketPath(shortHost, "default");
        var shortDir = Path.GetDirectoryName(shortPath)!;

        var longRuntime = Path.Combine(_temp, new string('a', 120));
        var longHost = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? longRuntime : null);
        var fallbackPath = LinkSocketPaths.CreateSocketPath(longHost, "very-long-profile-name-for-testing");
        var fallbackDir = Path.GetDirectoryName(fallbackPath)!;

        const UnixFileMode expectedMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Encoding.UTF8.GetByteCount(shortPath), Is.LessThanOrEqualTo(LinkSocketPaths.MaxUnixSocketPathBytes));
            Assert.That(shortDir, Is.EqualTo(Path.Combine(_temp, "subcore")));
            Assert.That(File.GetUnixFileMode(shortDir), Is.EqualTo(expectedMode));

            Assert.That(Encoding.UTF8.GetByteCount(fallbackPath), Is.LessThanOrEqualTo(LinkSocketPaths.MaxUnixSocketPathBytes));
            Assert.That(fallbackDir, Does.StartWith("/tmp/subcore-"));
            Assert.That(File.GetUnixFileMode(fallbackDir), Is.EqualTo(expectedMode));
        }
    }

    [Test]
    public async Task ConnectAsync_handles_handshake_concurrent_rpcs_events_and_remote_errors()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "default");

        using var transport = CreateTestTransport(socketPath);
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);

        Assert.That(client.HandshakeInfo, Is.Not.Null);
        Assert.That(client.HandshakeInfo!.ProtocolVersion, Is.EqualTo(LinkMarkers.ProtocolVersion));
        Assert.That(client.HandshakeInfo.LinkVersion, Is.EqualTo(LinkMarkers.LinkVersion));

        var receivedEvents = new List<LinkRpcEvent>();
        var eventSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += evt =>
        {
            lock (receivedEvents)
                receivedEvents.Add(evt);
            if (evt.Event == LinkEvents.MapReady)
                eventSignal.TrySetResult();
        };

        var pingTask = client.PingAsync();
        var echoTask = client.CallAsync<JsonElement>("test.echo", new { value = 42 });

        transport.BroadcastEvent(LinkEvents.MapReady, new { size = "250x250" });

        var ping = await pingTask;
        var echo = await echoTask;
        await eventSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var notPlaying = Assert.ThrowsAsync<LinkRemoteException>(
            () => client.CallAsync("test.not_playing"))!;
        var paused = Assert.ThrowsAsync<LinkRemoteException>(
            () => client.CallAsync("test.paused"))!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ping.Pong, Is.True);
            Assert.That(ping.ProgramState, Is.EqualTo("Playing"));
            Assert.That(echo.GetProperty("value").GetInt32(), Is.EqualTo(42));
            Assert.That(receivedEvents.Select(e => e.Event), Does.Contain(LinkEvents.MapReady));
            Assert.That(notPlaying.Code, Is.EqualTo(LinkErrorCodes.NotPlaying));
            Assert.That(paused.Code, Is.EqualTo(LinkErrorCodes.MainLoopPaused));
        }
    }

    [Test]
    public void ConnectActiveAsync_throws_clear_error_when_no_game_is_running()
    {
        var host = new HostEnvironment(_temp, name => name is "XDG_RUNTIME_DIR" or "XDG_CACHE_HOME" ? _temp : null);

        var ex = Assert.ThrowsAsync<SubcoreException>(() => LinkClient.ConnectActiveAsync(host))!;
        Assert.That(ex.Message, Does.Contain("No running Subcore test game with Link connected"));
    }

    [Test]
    public async Task ConnectActiveAsync_reconnects_via_RuntimeSessionStore()
    {
        using var game = new FakeGame();
        var mod = ModRepo.Open(game.WriteMod("repo"));
        game.WriteMod("game/Mods/test.mod");
        game.Does(FakeGame.Ready);

        var config = new SubcoreConfig();
        var launcher = new GameLauncher(game.Host, config, new PathResolver(game.Host, config, new PathOverrides(GameDir: game.Folder)), _ => { });
        var launched = launcher.Launch(mod, new LaunchOptions(), CancellationToken.None);

        Assert.That(launched.SocketPath, Is.Not.Null.And.Not.Empty);

        // Replace the socket path with a real LinkSocketTransport while the FakeGame process stays alive.
        using var transport = CreateTestTransport(launched.SocketPath!);
        transport.Start();

        await using (var first = await LinkClient.ConnectActiveAsync(game.Host))
        {
            var ping = await first.PingAsync();
            Assert.That(ping.Pong, Is.True);
        }

        // Simulate a fresh MCP server / CLI invocation reconnecting solely from session.json on disk.
        await using (var second = await LinkClient.ConnectActiveAsync(game.Host))
        {
            var ping = await second.PingAsync();
            Assert.That(ping.Pong, Is.True);
        }
    }

    [Test]
    public void GameLauncher_passes_SUBCORE_LINK_SOCKET_and_records_SocketPath_in_session()
    {
        using var game = new FakeGame();
        var mod = ModRepo.Open(game.WriteMod("repo"));
        game.WriteMod("game/Mods/test.mod");
        game.Does($"""echo "$SUBCORE_LINK_SOCKET" > "{game.Temp}/socket-env" """ + "\n" + FakeGame.Ready);

        var config = new SubcoreConfig();
        var launcher = new GameLauncher(game.Host, config, new PathResolver(game.Host, config, new PathOverrides(GameDir: game.Folder)), _ => { });
        var launched = launcher.Launch(mod, new LaunchOptions(), CancellationToken.None);

        var envSocket = File.ReadAllText(Path.Combine(game.Temp, "socket-env")).Trim();
        var active = new RuntimeSessionStore(game.Host).ActiveGame();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(launched.SocketPath, Is.Not.Null.And.Not.Empty);
            Assert.That(envSocket, Is.EqualTo(launched.SocketPath));
            Assert.That(active, Is.Not.Null);
            Assert.That(active!.SocketPath, Is.EqualTo(launched.SocketPath));
        }
    }

    [Test]
    public void DoctorChecker_reports_link_status()
    {
        using var game = new FakeGame();
        var modsDir = Directory.CreateDirectory(Path.Combine(game.Folder, "Mods")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_temp, "Projects")).FullName;

        var probes = new DoctorProbes(
            ProbeMcp: _ => new McpProbeResult(true, 10, "MCP server started (10 tools)"),
            RunCommand: (cmd, _) => cmd switch
            {
                "dotnet" => (true, 0, "10.0.100 [/usr/share/dotnet/sdk]\n"),
                "git" => (true, 0, "git version 2.47.0\n"),
                _ => (false, -1, string.Empty),
            },
            HasVulkanLoader: () => true,
            VulkanIcdDirs: []);

        var report = DoctorChecker.Run(
            game.Host,
            new SubcoreConfig(),
            new PathOverrides(projectsDir, game.Folder, modsDir),
            probes: probes);

        Assert.That(report.Link, Is.Not.Null);
        Assert.That(report.Link!.Name, Is.EqualTo("link"));
        Assert.That(report.Link.Status, Is.EqualTo(CheckStatus.Ok));
        Assert.That(report.Link.Detail, Does.Contain(LinkMarkers.LinkVersion));
    }

    private static LinkSocketTransport CreateTestTransport(string socketPath) =>
        new(
            socketPath,
            (req, _) =>
            {
                object? result = req.Method switch
                {
                    LinkMethods.Handshake => new LinkHandshakeResult(
                        LinkMarkers.ProtocolVersion,
                        LinkMarkers.LinkVersion,
                        "1.7.5028",
                        Environment.ProcessId,
                        "Playing",
                        true,
                        ["ludeon.rimworld", LinkMarkers.PackageId],
                        [LinkMethods.Handshake, LinkMethods.Ping]),
                    LinkMethods.Ping => new LinkPingResult(
                        true,
                        Environment.CurrentManagedThreadId,
                        true,
                        120,
                        "Playing",
                        500,
                        3.5),
                    "test.echo" => req.Params,
                    "test.not_playing" => throw new LinkTransportException(LinkErrorCodes.NotPlaying, "Not in a game."),
                    "test.paused" => throw new LinkTransportException(LinkErrorCodes.MainLoopPaused, "Main loop paused."),
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };
                return Task.FromResult(result);
            });
}
