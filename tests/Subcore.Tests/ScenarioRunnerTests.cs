using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Link;
using Subcore.Core.Scenarios;
using Subcore.Link;

namespace Subcore.Tests;

[TestFixture]
[SupportedOSPlatform("linux")]
public class ScenarioRunnerTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-scenario-runner-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public async Task RunAsync_executes_setup_steps_sim_advance_and_evaluates_passing_assertions()
    {
        var recordedCalls = new ConcurrentQueue<(string Method, JsonElement? Params)>();
        await using var harness = new MockLinkHarness(_temp, (req, _) =>
        {
            recordedCalls.Enqueue((req.Method, req.Params));
            return Task.FromResult<object?>(req.Method switch
            {
                LinkMethods.SimSetup => FastSimContracts.BuildSetupResponse(
                    FastSimContracts.ParseSetup(req.Params).Seed ?? "alpha-1",
                    12345,
                    "Cassandra",
                    "Rough",
                    0,
                    new LinkGridPoint(250, 250),
                    true,
                    true),
                LinkMethods.ActSpawn => ActionContracts.BuildSpawnResult(
                    ActionContracts.ParseSpawn(req.Params).Def ?? "Steel",
                    150,
                    [1001],
                    50,
                    50),
                LinkMethods.ActIncident => ActionContracts.BuildIncidentResult(
                    ActionContracts.ParseIncident(req.Params).Def,
                    true,
                    500f),
                LinkMethods.ActTime => ActionContracts.BuildTimeInstantResult(
                    ActionContracts.ParseTime(req.Params).Ticks,
                    "Superfast",
                    false),
                LinkMethods.ActPawn => ActionContracts.BuildPawnResult(
                    $"Applied action {ActionContracts.ParsePawn(req.Params).Action}",
                    1,
                    "Colonist_1",
                    false,
                    false,
                    0.9f),
                LinkMethods.ActDevAction => ActionContracts.BuildDevActionExecResult(
                    ActionContracts.ParseDevAction(req.Params).Name!,
                    "HealAll",
                    "General"),
                LinkMethods.ActSaveReload => ActionContracts.BuildSaveReloadResult(
                    ActionContracts.ParseSaveReload(req.Params).SaveName,
                    0,
                    3),
                LinkMethods.SimAdvance => FastSimContracts.BuildAdvanceResponse(
                    storytellerOnly: false,
                    seed: FastSimContracts.ParseAdvance(req.Params).Seed,
                    ticksRequested: 12000,
                    ticksAdvanced: 12000,
                    ticksGame: 12000,
                    rawWallSeconds: 1.5,
                    observedMinTps: 4500.0,
                    timedOut: false,
                    incidentCounts: new Dictionary<string, int> { ["RaidEnemy"] = 2 }),
                LinkMethods.StateOverview => new StateOverviewResult(
                    TicksGame: 12000,
                    DaysPassed: 1,
                    DateString: "1st of Aprimay, 5500",
                    TimeSpeed: "Normal",
                    Paused: false,
                    MapCount: 1,
                    MapSize: new LinkGridPoint(250, 250),
                    Biome: "TemperateForest",
                    ColonistCount: 3,
                    PrisonerCount: 0,
                    AnimalCount: 0,
                    HostileCount: 0,
                    WealthTotal: 12500f,
                    WealthItems: 5000f,
                    WealthBuildings: 5000f,
                    WealthPawns: 2500f,
                    Storyteller: new DefLabelSummary("Cassandra", "Cassandra Classic"),
                    Difficulty: new DefLabelSummary("Rough", "Strive to Survive"),
                    ThreatPoints: 300f,
                    ProgramState: "Playing"),
                LinkMethods.StateStoryteller => new StateStorytellerResult(
                    "Cassandra",
                    "Cassandra Classic",
                    "Rough",
                    "Strive to Survive",
                    300f,
                    12000,
                    1,
                    new CappedListResult<QueuedIncidentInfo>(0, 0, []),
                    new CappedListResult<LastFireTickInfo>(0, 0, []),
                    new CappedListResult<RecentIncidentInfo>(0, 0, []),
                    new StorytellerIncidentCounts(0, 0, 0, 0, 0)),
                LinkMethods.StatePawns => new CappedListResult<PawnSummaryResult>(3, 0, []),
                LinkMethods.StateThings => new StateThingsListResult(150, 150, 0, []),
                LinkMethods.StateDef => new StateDefFieldResult("ThingDef", StateContracts.ParseDef(req.Params).DefName, "label", "steel", "String"),
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
            });
        });

        var runner = new ScenarioRunner(harness.CreateSessionAsync);
        var scenario = ScenarioParser.Parse("""
            name: full-mock-run
            seed: alpha-1
            storyteller: Cassandra
            difficulty: Rough
            run_ticks: 12000
            setup:
              - type: spawn
                def: Steel
                count: 150
                x: 50
                z: 50
              - type: incident
                def: RaidEnemy
                points: 500
                forced: true
              - type: time
                speed: 3
                paused: false
              - type: pawn
                action: damage
                target: Colonist_1
                amount: 12
              - type: dev_action
                name: HealAll
              - type: save_and_reload
                save_name: mid-raid
            assertions:
              - metric: colonists
                equals: 3
              - metric: pawns
                target: colonists
                equals: 3
              - metric: things
                target: Steel
                min: 100
              - metric: wealth
                min: 1000
              - metric: incident_count
                target: RaidEnemy
                equals: 2
              - metric: def_field
                target: ThingDef.Steel.label
                string_equals: steel
              - metric: ticks_elapsed
                equals: 12000
              - metric: tps_mean
                min: 1000
              - metric: program_state
                string_equals: Playing
              - metric: log_errors
                equals: 0
            """);

        var report = await runner.RunAsync(scenario, mod: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, report.Error);
            Assert.That(report.ScenarioName, Is.EqualTo("full-mock-run"));
            Assert.That(report.SeedsRun, Is.EqualTo(1));
            Assert.That(report.SeedsPassed, Is.EqualTo(1));
            Assert.That(report.SeedsFailed, Is.EqualTo(0));
            Assert.That(report.Runs, Has.Count.EqualTo(1));
            Assert.That(report.Runs[0].TicksElapsed, Is.EqualTo(12000));
            Assert.That(report.Runs[0].Assertions.All(a => a.Passed), Is.True);

            var methods = recordedCalls.Select(c => c.Method).ToList();
            Assert.That(methods, Does.Contain(LinkMethods.SimSetup));
            Assert.That(methods, Does.Contain(LinkMethods.ActSpawn));
            Assert.That(methods, Does.Contain(LinkMethods.ActIncident));
            Assert.That(methods, Does.Contain(LinkMethods.ActTime));
            Assert.That(methods, Does.Contain(LinkMethods.ActPawn));
            Assert.That(methods, Does.Contain(LinkMethods.ActDevAction));
            Assert.That(methods, Does.Contain(LinkMethods.ActSaveReload));
            Assert.That(methods, Does.Contain(LinkMethods.SimAdvance));
            Assert.That(methods, Does.Contain(LinkMethods.StateOverview));
            Assert.That(methods, Does.Contain(LinkMethods.StateStoryteller));
            Assert.That(methods, Does.Contain(LinkMethods.StatePawns));
            Assert.That(methods, Does.Contain(LinkMethods.StateThings));
            Assert.That(methods, Does.Contain(LinkMethods.StateDef));
        }
    }

    [Test]
    public async Task RunAsync_runs_multiple_seeds_and_reports_partial_failure_with_implicit_log_error_check()
    {
        await using var harness = new MockLinkHarness(
            _temp,
            (req, _) => Task.FromResult<object?>(req.Method switch
            {
                LinkMethods.SimSetup => new { ok = true },
                LinkMethods.SimAdvance => new
                {
                    ok = true,
                    ticks_advanced = 6000,
                    days_advanced = 0.1,
                    ticks_game = 6000,
                    wall_seconds = 0.5,
                    mean_tps = 12000.0,
                    min_tps = 10000.0,
                    timed_out = false,
                    incident_counts = new Dictionary<string, int>(),
                },
                LinkMethods.StateOverview => new
                {
                    ticks_game = 6000,
                    colonist_count = 3,
                    wealth_total = 5000.0,
                    program_state = "Playing",
                },
                LinkMethods.StateStoryteller => new { storyteller_def = "Cassandra" },
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
            }),
            logCountsBySeed: seed => seed == "seed-2"
                ? (2, 1, ["NullReferenceException in TestMod", "Failed to spawn item"])
                : (0, 0, []));

        var runner = new ScenarioRunner(harness.CreateSessionAsync);
        var scenario = ScenarioParser.Parse("""
            name: multi-seed-implicit-log-check
            seeds: [seed-1, seed-2]
            allow_errors: false
            run_ticks: 6000
            assertions:
              - metric: colonists
                min: 1
            """);

        var report = await runner.RunAsync(scenario, mod: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.SeedsRun, Is.EqualTo(2));
            Assert.That(report.SeedsPassed, Is.EqualTo(1));
            Assert.That(report.SeedsFailed, Is.EqualTo(1));

            Assert.That(report.Runs[0].Seed, Is.EqualTo("seed-1"));
            Assert.That(report.Runs[0].Passed, Is.True);
            Assert.That(report.Runs[0].LogErrors, Is.EqualTo(0));

            Assert.That(report.Runs[1].Seed, Is.EqualTo("seed-2"));
            Assert.That(report.Runs[1].Passed, Is.False);
            Assert.That(report.Runs[1].LogErrors, Is.EqualTo(2));
            Assert.That(
                report.Runs[1].Assertions.Any(a => !a.Passed && a.Metric == "log_errors"),
                Is.True);
        }
    }

    [Test]
    public async Task RunAsync_surfaces_sim_advance_timeout_as_failed_seed()
    {
        await using var harness = new MockLinkHarness(_temp, (req, _) => Task.FromResult<object?>(req.Method switch
        {
            LinkMethods.SimSetup => new { ok = true },
            LinkMethods.SimAdvance => new
            {
                ok = true,
                ticks_advanced = 1200,
                days_advanced = 0.02,
                ticks_game = 1200,
                wall_seconds = 5.0,
                mean_tps = 240.0,
                min_tps = 180.0,
                timed_out = true,
                incident_counts = new Dictionary<string, int>(),
            },
            _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unexpected method '{req.Method}'."),
        }));

        var runner = new ScenarioRunner(harness.CreateSessionAsync);
        var scenario = ScenarioParser.Parse("""
            name: timeout-scenario
            seed: timeout-seed
            max_wall_seconds: 5
            run_ticks: 60000
            assertions:
              - metric: ticks_elapsed
                equals: 60000
            """);

        var report = await runner.RunAsync(scenario, mod: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.SeedsRun, Is.EqualTo(1));
            Assert.That(report.SeedsPassed, Is.EqualTo(0));
            Assert.That(report.SeedsFailed, Is.EqualTo(1));
            Assert.That(report.Runs[0].Passed, Is.False);
            Assert.That(report.Runs[0].TicksElapsed, Is.EqualTo(1200));
            Assert.That(report.Runs[0].Error, Does.Contain("timed out"));
        }
    }

    [Test]
    public async Task RunFileAsync_loads_fixture_storyteller_pacing_scenario_and_passes_against_mock_link()
    {
        var fixturePath = Path.Combine(Repo.Fixtures, "Storyteller", "Scenarios", "pacing.yaml");
        var parsed = ScenarioParser.ParseFile(fixturePath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parsed.EffectiveRunTicks, Is.EqualTo(6_000_000));
            Assert.That(parsed.Storyteller, Is.EqualTo("SubcoreFixture_Storyteller"));
            Assert.That(parsed.StorytellerOnlyMode, Is.True);
            Assert.That(parsed.Assertions, Has.Count.EqualTo(3));
        }

        await using var harness = new MockLinkHarness(_temp, (req, _) => Task.FromResult<object?>(req.Method switch
        {
            LinkMethods.SimSetup => new { ok = true },
            LinkMethods.SimAdvance => new
            {
                ok = true,
                mode = "storyteller_only",
                ticks_advanced = 6_000_000,
                days_advanced = 100.0,
                ticks_game = 6_000_000,
                wall_seconds = 0.25,
                mean_tps = 24_000_000.0,
                min_tps = 20_000_000.0,
                timed_out = false,
                incident_counts = new Dictionary<string, int> { ["VisitorGroup"] = 8 },
            },
            LinkMethods.StateOverview => new
            {
                ticks_game = 6_000_000,
                colonist_count = 3,
                wealth_total = 4200.0,
                program_state = "Playing",
            },
            LinkMethods.StateStoryteller => new
            {
                storyteller_def = "SubcoreFixture_Storyteller",
            },
            _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
        }));

        var runner = new ScenarioRunner(harness.CreateSessionAsync);
        var report = await runner.RunFileAsync(fixturePath, mod: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, report.Error);
            Assert.That(report.ScenarioName, Is.EqualTo("storyteller-pacing"));
            Assert.That(report.SeedsRun, Is.EqualTo(1));
            Assert.That(report.SeedsPassed, Is.EqualTo(1));
            Assert.That(report.Runs[0].TicksElapsed, Is.EqualTo(6_000_000));
            Assert.That(report.Runs[0].Assertions, Has.Count.EqualTo(3));
            Assert.That(report.Runs[0].Assertions.All(a => a.Passed), Is.True);
        }
    }

    [Test]
    public async Task RunAsync_surfaces_throwing_ReadLogCounts_as_error_and_warning()
    {
        var warnings = new ConcurrentQueue<string>();
        await using var harness = new MockLinkHarness(
            _temp,
            (req, _) => Task.FromResult<object?>(req.Method switch
            {
                LinkMethods.SimSetup => new { ok = true },
                LinkMethods.StateOverview => new
                {
                    ticks_game = 100,
                    colonist_count = 3,
                    wealth_total = 4000.0,
                    program_state = "Playing",
                },
                LinkMethods.StateStoryteller => new { storyteller_def = "Cassandra" },
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
            }),
            logCountsBySeed: _ => throw new IOException("log file locked"));

        var runner = new ScenarioRunner(harness.CreateSessionAsync, warnings.Enqueue);
        var scenario = ScenarioParser.Parse("""
            name: throwing-log-counts
            seed: s1
            assertions:
              - metric: colonists
                min: 1
            """);

        var report = await runner.RunAsync(scenario, mod: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.SeedsFailed, Is.EqualTo(1));
            Assert.That(report.Runs[0].Passed, Is.False);
            Assert.That(report.Runs[0].LogErrors, Is.EqualTo(1));
            Assert.That(report.Runs[0].Error, Does.Contain("Failed to read scenario log counts").And.Contain("log file locked"));
            Assert.That(report.Runs[0].Assertions.Any(a => !a.Passed && a.Metric == "log_errors"), Is.True);
            Assert.That(warnings.ToArray(), Has.Some.Contains("log file locked"));
        }
    }

    private sealed class MockLinkHarness : IAsyncDisposable
    {
        private readonly string _socketPath;
        private readonly LinkSocketTransport _transport;
        private readonly Func<string, (int Errors, int Warnings, IReadOnlyList<string> RecentErrors)> _logCountsBySeed;

        public MockLinkHarness(
            string tempDir,
            Func<LinkRpcRequest, CancellationToken, Task<object?>> handler,
            Func<string, (int Errors, int Warnings, IReadOnlyList<string> RecentErrors)>? logCountsBySeed = null)
        {
            _socketPath = Path.Combine(tempDir, $"link-{Guid.NewGuid():N}.sock");
            _logCountsBySeed = logCountsBySeed ?? (_ => (0, 0, []));

            _transport = new LinkSocketTransport(_socketPath, (req, ct) =>
            {
                if (req.Method == LinkMethods.Handshake)
                {
                    return Task.FromResult<object?>(new LinkHandshakeResult(
                        LinkMarkers.ProtocolVersion,
                        LinkMarkers.LinkVersion,
                        "1.7.0",
                        12345,
                        "Playing",
                        true,
                        ["ludeon.rimworld"],
                        [LinkMethods.Handshake, LinkMethods.SimSetup, LinkMethods.SimAdvance]));
                }

                return handler(req, ct);
            });
            _transport.HasCompletedStartup = true;
            _transport.Start();
        }

        public async Task<IScenarioSession> CreateSessionAsync(
            ScenarioDefinition scenario,
            string seed,
            ScenarioRunOptions options,
            CancellationToken ct)
        {
            var client = await LinkClient.ConnectAsync(_socketPath, options.RpcTimeout, ct).ConfigureAwait(false);
            return new MockScenarioSession(client, () => _logCountsBySeed(seed));
        }

        public ValueTask DisposeAsync()
        {
            _transport.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MockScenarioSession(
        LinkClient client,
        Func<(int Errors, int Warnings, IReadOnlyList<string> RecentErrors)> readLogCounts) : IScenarioSession
    {
        public LinkClient Client { get; } = client;

        public (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts() => readLogCounts();

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }
}
