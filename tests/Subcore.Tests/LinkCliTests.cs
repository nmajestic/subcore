using System.Collections.Concurrent;
using System.CommandLine;
using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[NonParallelizable]
public class LinkCliTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-link-cli-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public void Create_registers_all_23_subcommands()
    {
        var link = LinkCommand.Create();
        var names = link.Subcommands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

        string[] expected =
        [
            "ping",
            "status",
            "overview",
            "pawns",
            "things",
            "def",
            "storyteller",
            "messages",
            "perf",
            "ui-tree",
            "spawn",
            "incident",
            "time",
            "pawn",
            "dev-action",
            "save-reload",
            "patches",
            "reload-xml",
            "reload-csharp",
            "capabilities",
            "inspect",
            "eval",
            "trace",
        ];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(names.Count, Is.EqualTo(23));
            foreach (var name in expected)
                Assert.That(names, Does.Contain(name), $"Missing subcommand '{name}'.");
        }
    }

    [Test]
    public async Task LinkCommand_json_mode_forwards_exact_methods_and_params_for_ping_overview_def_spawn_time_and_patches()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "cli-test");
        var recorded = new ConcurrentQueue<(string Method, JsonElement? Params)>();

        using var transport = CreateMockTransport(socketPath, recorded);
        transport.Start();

        var (pingCode, pingOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "ping"]);

        var (overviewCode, overviewOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "overview"]);

        var (defCode, defOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "def", "Steel", "--type", "ThingDef", "--field", "statBases.MaxHitPoints"]);

        var (spawnCode, spawnOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "spawn", "SculptureSmall", "--count", "2", "--x", "10", "--z", "20", "--stuff", "Gold", "--quality", "Masterwork", "--faction", "player"]);

        var (timeCode, timeOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "time", "--speed", "fast", "--pause", "--ticks", "120", "--days", "0.5"]);

        var (patchesCode, patchesOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "patches", "--mod", "example.mod", "--target", "Pawn.Tick", "--limit", "25"]);

        var requests = recorded.Where(r => r.Method != LinkMethods.Handshake).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pingCode, Is.EqualTo(0));
            Assert.That(overviewCode, Is.EqualTo(0));
            Assert.That(defCode, Is.EqualTo(0));
            Assert.That(spawnCode, Is.EqualTo(0));
            Assert.That(timeCode, Is.EqualTo(0));
            Assert.That(patchesCode, Is.EqualTo(0));

            Assert.That(requests.Select(r => r.Method), Is.EqualTo(new[]
            {
                LinkMethods.Ping,
                LinkMethods.StateOverview,
                LinkMethods.StateDef,
                LinkMethods.ActSpawn,
                LinkMethods.ActTime,
                LinkMethods.HarmonyPatches,
            }));

            using var pingJson = JsonDocument.Parse(pingOut);
            Assert.That(pingJson.RootElement.GetProperty("pong").GetBoolean(), Is.True);

            using var overviewJson = JsonDocument.Parse(overviewOut);
            Assert.That(overviewJson.RootElement.GetProperty("colonist_count").GetInt32(), Is.EqualTo(3));

            var defParams = requests[2].Params!.Value;
            Assert.That(defParams.GetProperty("def_name").GetString(), Is.EqualTo("Steel"));
            Assert.That(defParams.GetProperty("def_type").GetString(), Is.EqualTo("ThingDef"));
            Assert.That(defParams.GetProperty("field").GetString(), Is.EqualTo("statBases.MaxHitPoints"));
            using var defJson = JsonDocument.Parse(defOut);
            Assert.That(defJson.RootElement.GetProperty("def_name").GetString(), Is.EqualTo("Steel"));

            var spawnParams = requests[3].Params!.Value;
            Assert.That(spawnParams.GetProperty("def").GetString(), Is.EqualTo("SculptureSmall"));
            Assert.That(spawnParams.GetProperty("count").GetInt32(), Is.EqualTo(2));
            Assert.That(spawnParams.GetProperty("x").GetInt32(), Is.EqualTo(10));
            Assert.That(spawnParams.GetProperty("z").GetInt32(), Is.EqualTo(20));
            Assert.That(spawnParams.GetProperty("stuff").GetString(), Is.EqualTo("Gold"));
            Assert.That(spawnParams.GetProperty("quality").GetString(), Is.EqualTo("Masterwork"));
            Assert.That(spawnParams.GetProperty("faction").GetString(), Is.EqualTo("player"));
            using var spawnJson = JsonDocument.Parse(spawnOut);
            Assert.That(spawnJson.RootElement.GetProperty("ok").GetBoolean(), Is.True);

            var timeParams = requests[4].Params!.Value;
            Assert.That(timeParams.GetProperty("speed").GetString(), Is.EqualTo("fast"));
            Assert.That(timeParams.GetProperty("paused").GetBoolean(), Is.True);
            Assert.That(timeParams.GetProperty("ticks").GetInt32(), Is.EqualTo(120));
            Assert.That(timeParams.GetProperty("days").GetDouble(), Is.EqualTo(0.5));
            using var timeJson = JsonDocument.Parse(timeOut);
            Assert.That(timeJson.RootElement.GetProperty("ok").GetBoolean(), Is.True);

            var patchesParams = requests[5].Params!.Value;
            Assert.That(patchesParams.GetProperty("mod").GetString(), Is.EqualTo("example.mod"));
            Assert.That(patchesParams.GetProperty("target").GetString(), Is.EqualTo("Pawn.Tick"));
            Assert.That(patchesParams.GetProperty("limit").GetInt32(), Is.EqualTo(25));
            using var patchesJson = JsonDocument.Parse(patchesOut);
            Assert.That(patchesJson.RootElement.GetProperty("harmony_loaded").GetBoolean(), Is.True);
        }
    }

    [Test]
    public async Task LinkCommand_text_mode_prints_summary_or_key_values()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "cli-text");
        var recorded = new ConcurrentQueue<(string Method, JsonElement? Params)>();

        using var transport = CreateMockTransport(socketPath, recorded);
        transport.Start();

        var (pingCode, pingOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "ping"]);

        var (spawnCode, spawnOut, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "spawn", "Steel", "--count", "5"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pingCode, Is.EqualTo(0));
            Assert.That(pingOut, Does.Contain("pong: true"));
            Assert.That(pingOut, Does.Contain("program_state: Playing"));

            Assert.That(spawnCode, Is.EqualTo(0));
            Assert.That(spawnOut.Trim(), Is.EqualTo("Spawned 5x Steel at (10, 20)"));
        }
    }

    [Test]
    public async Task LinkCommand_pawn_supports_draft_undraft_severity_and_rejects_removed_or_mismatched_options()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "cli-pawn");
        var recorded = new ConcurrentQueue<(string Method, JsonElement? Params)>();

        using var transport = CreateMockTransport(socketPath, recorded);
        transport.Start();

        var (draftCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "pawn", "Bob", "--draft"]);

        var (undraftCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "pawn", "Bob", "--undraft"]);

        var (hediffCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "pawn", "Bob", "--action", "add_hediff", "--hediff", "Flu", "--severity", "0.4"]);

        var (badSeverityActionCode, _, badSeverityActionErr) = await InvokeAsync(
            ["link", "--socket", socketPath, "pawn", "Bob", "--action", "heal", "--severity", "0.4"]);

        var (badSeverityValueCode, _, badSeverityValueErr) = await InvokeAsync(
            ["link", "--socket", socketPath, "pawn", "Bob", "--action", "add_hediff", "--hediff", "Flu", "--severity", "0"]);

        var (draftConflictCode, _, draftConflictErr) = await InvokeAsync(
            ["link", "--socket", socketPath, "pawn", "Bob", "--draft", "--action", "heal"]);

        var (removedJobCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "pawn", "Bob", "--action", "heal", "--job", "Wait"]);

        var (removedXCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "pawn", "Bob", "--action", "heal", "--x", "10"]);

        var (removedZCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "pawn", "Bob", "--action", "heal", "--z", "20"]);

        var requests = recorded.Where(r => r.Method == LinkMethods.ActPawn).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(draftCode, Is.EqualTo(0));
            Assert.That(undraftCode, Is.EqualTo(0));
            Assert.That(hediffCode, Is.EqualTo(0));
            Assert.That(requests, Has.Count.EqualTo(3));

            var draftParams = requests[0].Params!.Value;
            Assert.That(draftParams.GetProperty("target").GetString(), Is.EqualTo("Bob"));
            Assert.That(draftParams.GetProperty("action").GetString(), Is.EqualTo("draft"));
            Assert.That(draftParams.TryGetProperty("draft", out _), Is.False);

            var undraftParams = requests[1].Params!.Value;
            Assert.That(undraftParams.GetProperty("action").GetString(), Is.EqualTo("undraft"));
            Assert.That(undraftParams.TryGetProperty("undraft", out _), Is.False);

            var hediffParams = requests[2].Params!.Value;
            Assert.That(hediffParams.GetProperty("action").GetString(), Is.EqualTo("add_hediff"));
            Assert.That(hediffParams.GetProperty("hediff").GetString(), Is.EqualTo("Flu"));
            Assert.That(hediffParams.GetProperty("severity").GetDouble(), Is.EqualTo(0.4).Within(1e-6));

            Assert.That(badSeverityActionCode, Is.Not.EqualTo(0));
            Assert.That(badSeverityActionErr, Does.Contain("Parameter 'severity' is only valid for 'add_hediff', not 'heal'."));

            Assert.That(badSeverityValueCode, Is.Not.EqualTo(0));
            Assert.That(badSeverityValueErr, Does.Contain("Parameter 'severity' must be a finite number greater than 0."));

            Assert.That(draftConflictCode, Is.Not.EqualTo(0));
            Assert.That(draftConflictErr, Does.Contain("--draft"));

            Assert.That(removedJobCode, Is.Not.EqualTo(0));
            Assert.That(removedXCode, Is.Not.EqualTo(0));
            Assert.That(removedZCode, Is.Not.EqualTo(0));
        }
    }

    [Test]
    public async Task LinkCommand_incident_defaults_to_forced_supports_no_force_hides_force_and_rejects_both()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "cli-incident");
        var recorded = new ConcurrentQueue<(string Method, JsonElement? Params)>();

        using var transport = CreateMockTransport(socketPath, recorded);
        transport.Start();

        var (defaultCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "incident", "RaidEnemy", "--points", "500"]);

        var (noForceCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "incident", "RaidEnemy", "--no-force"]);

        var (legacyForceCode, _, _) = await InvokeAsync(
            ["link", "--socket", socketPath, "--json", "incident", "RaidEnemy", "--force"]);

        var (bothCode, _, bothErr) = await InvokeAsync(
            ["link", "--socket", socketPath, "incident", "RaidEnemy", "--force", "--no-force"]);

        var (helpCode, helpOut, _) = await InvokeAsync(
            ["link", "incident", "--help"]);

        var requests = recorded.Where(r => r.Method == LinkMethods.ActIncident).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(defaultCode, Is.EqualTo(0));
            Assert.That(noForceCode, Is.EqualTo(0));
            Assert.That(legacyForceCode, Is.EqualTo(0));
            Assert.That(requests, Has.Count.EqualTo(3));

            var defaultParams = requests[0].Params!.Value;
            Assert.That(defaultParams.GetProperty("def").GetString(), Is.EqualTo("RaidEnemy"));
            Assert.That(defaultParams.GetProperty("forced").GetBoolean(), Is.True);
            Assert.That(defaultParams.GetProperty("points").GetDouble(), Is.EqualTo(500.0));

            var noForceParams = requests[1].Params!.Value;
            Assert.That(noForceParams.GetProperty("forced").GetBoolean(), Is.False);

            var legacyForceParams = requests[2].Params!.Value;
            Assert.That(legacyForceParams.GetProperty("forced").GetBoolean(), Is.True);

            Assert.That(bothCode, Is.Not.EqualTo(0));
            Assert.That(bothErr, Does.Contain("--force").And.Contain("--no-force"));

            Assert.That(helpCode, Is.EqualTo(0));
            Assert.That(helpOut, Does.Contain("--no-force"));
            Assert.That(helpOut, Does.Contain("normal conditions"));
            Assert.That(helpOut, Does.Not.Contain("--force "));
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> InvokeAsync(string[] args)
    {
        var root = new RootCommand("Test root");
        root.Options.Add(new Option<bool>("--json") { Recursive = true });
        root.Subcommands.Add(LinkCommand.Create());

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();

        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        try
        {
            var parseResult = root.Parse(args);
            var code = await parseResult.InvokeAsync().ConfigureAwait(false);
            return (code, outWriter.ToString(), errWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    private static LinkSocketTransport CreateMockTransport(
        string socketPath,
        ConcurrentQueue<(string Method, JsonElement? Params)> recorded)
    {
        return new LinkSocketTransport(
            socketPath,
            (req, _) =>
            {
                JsonElement? clonedParams = req.Params is { } p ? p.Clone() : null;
                recorded.Enqueue((req.Method, clonedParams));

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
                        [
                            LinkMethods.Handshake,
                            LinkMethods.Ping,
                            LinkMethods.StateOverview,
                            LinkMethods.StateDef,
                            LinkMethods.ActSpawn,
                            LinkMethods.ActIncident,
                            LinkMethods.ActPawn,
                            LinkMethods.ActTime,
                            LinkMethods.HarmonyPatches,
                        ]),
                    LinkMethods.Ping => new LinkPingResult(
                        true,
                        Environment.CurrentManagedThreadId,
                        true,
                        100,
                        "Playing",
                        500,
                        1.5),
                    LinkMethods.StateOverview => new
                    {
                        ticks_game = 500,
                        colonist_count = 3,
                        time_speed = "Normal",
                        paused = false,
                    },
                    LinkMethods.StateDef => new
                    {
                        def_type = "ThingDef",
                        def_name = "Steel",
                        field = "statBases.MaxHitPoints",
                        value = 100.0,
                    },
                    LinkMethods.ActSpawn => new
                    {
                        ok = true,
                        summary = $"Spawned {(clonedParams?.TryGetProperty("count", out var c) == true ? c.GetInt32() : 1)}x {clonedParams?.GetProperty("def").GetString()} at (10, 20)",
                        count = 2,
                    },
                    LinkMethods.ActIncident => new
                    {
                        ok = true,
                        executed = true,
                        allowed = true,
                        def = clonedParams?.GetProperty("def").GetString() ?? "RaidEnemy",
                        forced = clonedParams?.TryGetProperty("forced", out var f) == true && f.GetBoolean(),
                        points = clonedParams?.TryGetProperty("points", out var pts) == true ? pts.GetDouble() : 0.0,
                        summary = $"Triggered incident {clonedParams?.GetProperty("def").GetString()}",
                    },
                    LinkMethods.ActPawn => new
                    {
                        ok = true,
                        summary = $"Applied {clonedParams?.GetProperty("action").GetString()} to {clonedParams?.GetProperty("target").GetString()}",
                        pawn_id = 1,
                        pawn_name = clonedParams?.GetProperty("target").GetString() ?? "Bob",
                        dead = false,
                        downed = false,
                        health_pct = 1.0f,
                    },
                    LinkMethods.ActTime => new
                    {
                        ok = true,
                        summary = "Advanced 120 tick(s) (0.00d) to tick 620 in 5ms",
                        ticks_advanced = 120,
                    },
                    LinkMethods.HarmonyPatches => new
                    {
                        harmony_loaded = true,
                        total_methods = 1,
                        total_patches = 1,
                        methods = Array.Empty<object>(),
                    },
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };

                return Task.FromResult<object?>(result);
            });
    }
}
