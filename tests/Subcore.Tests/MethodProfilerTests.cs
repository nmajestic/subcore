using System.Collections.Concurrent;
using System.CommandLine;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.Json;
using HarmonyLib;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Core.Scenarios;
using Subcore.Link;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

[TestFixture]
[NonParallelizable]
public class MethodProfilerTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-method-profiler-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public void Aggregator_computes_calls_mean_p99_total_bytes_per_tick_and_unattributed_summary()
    {
        // Use a deterministic stopwatch frequency of 1,000,000 ticks/sec (1 tick = 0.001 ms).
        var agg = new MethodProfileAggregator(stopwatchFrequency: 1_000_000);
        var heavySlot = agg.RegisterMethod("HeavyMod.CompHeavy.CompTick", "author.heavymod");
        var lightSlot = agg.RegisterMethod("LightMod.CompLight.CompTick", "author.lightmod");
        agg.RegisterMethod("IdleMod.Unused.CompTick", "author.idlemod"); // 0 calls -> excluded from top_methods

        // Record 100 samples for HeavyMod: 98 calls at 1.0 ms, 1 call at 5.0 ms, 1 call at 10.0 ms.
        // Sorted: [1.0 x98, 5.0, 10.0]. Nearest-rank p99 = ceil(0.99 * 100) - 1 = index 98 => 5.0 ms.
        for (var i = 0; i < 98; i++)
            agg.RecordSample(heavySlot, elapsedStopwatchTicks: 1000, allocatedBytes: 600);
        agg.RecordSample(heavySlot, elapsedStopwatchTicks: 5000, allocatedBytes: 600);
        agg.RecordSample(heavySlot, elapsedStopwatchTicks: 10000, allocatedBytes: 600);

        // Record 60 samples for LightMod: 0.2 ms each, 120 B each.
        for (var i = 0; i < 60; i++)
            agg.RecordSample(lightSlot, elapsedStopwatchTicks: 200, allocatedBytes: 120);

        // Total heavy = 98 + 5 + 10 = 113.0 ms, mean = 1.13 ms, bytes = 60,000 => 1000 B/tick over 60 ticks.
        // Total light = 12.0 ms, mean = 0.2 ms, bytes = 7,200 => 120 B/tick over 60 ticks.
        // Attributed total = 125.0 ms; sampled elapsed = 200.0 ms => unattributed = 75.0 ms (37.5%).
        // Window allocated = 100,000 B; attributed = 67,200 B => unattributed = 32,800 B => 546.67 B/tick.
        var report = agg.BuildReport(
            ticksSampled: 60,
            sampledElapsedMs: 200.0,
            windowAllocatedBytes: 100_000,
            topN: 10);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Enabled, Is.True);
            Assert.That(report.InstrumentedCount, Is.EqualTo(3));
            Assert.That(report.TotalTrackedMethods, Is.EqualTo(2));
            Assert.That(report.TopMethods, Has.Count.EqualTo(2));

            var first = report.TopMethods[0];
            Assert.That(first.Symbol, Is.EqualTo("HeavyMod.CompHeavy.CompTick"));
            Assert.That(first.Mod, Is.EqualTo("author.heavymod"));
            Assert.That(first.Calls, Is.EqualTo(100));
            Assert.That(first.TotalMs, Is.EqualTo(113.0).Within(1e-4));
            Assert.That(first.MeanMs, Is.EqualTo(1.13).Within(1e-4));
            Assert.That(first.P99Ms, Is.EqualTo(5.0).Within(1e-4));
            Assert.That(first.BytesPerTick, Is.EqualTo(1000.0).Within(1e-2));

            var second = report.TopMethods[1];
            Assert.That(second.Symbol, Is.EqualTo("LightMod.CompLight.CompTick"));
            Assert.That(second.Mod, Is.EqualTo("author.lightmod"));
            Assert.That(second.Calls, Is.EqualTo(60));
            Assert.That(second.MeanMs, Is.EqualTo(0.2).Within(1e-4));
            Assert.That(second.P99Ms, Is.EqualTo(0.2).Within(1e-4));
            Assert.That(second.BytesPerTick, Is.EqualTo(120.0).Within(1e-2));

            Assert.That(report.AttributedTotalMs, Is.EqualTo(125.0).Within(1e-4));
            Assert.That(report.UnattributedMs, Is.EqualTo(75.0).Within(1e-4));
            Assert.That(report.UnattributedPct, Is.EqualTo(37.5).Within(0.1));
            Assert.That(report.UnattributedBytesPerTick, Is.EqualTo(546.67).Within(0.01));
            Assert.That(report.UnattributedSummary, Does.StartWith("Unattributed/vanilla:"));
            Assert.That(report.UnattributedSummary, Does.Contain("75.00 ms"));
            Assert.That(report.UnattributedSummary, Does.Contain("37.5%"));
            Assert.That(report.UnattributedSummary, Does.Contain("B/tick"));
        }
    }

    [Test]
    public void Aggregator_caps_top_n_at_default_10_and_max_25()
    {
        var agg = new MethodProfileAggregator(stopwatchFrequency: 1_000_000);
        for (var i = 1; i <= 40; i++)
        {
            agg.RecordSample($"Mod{i}.Comp.CompTick", $"author.mod{i}", elapsedMs: i * 0.1, allocatedBytes: i * 100);
        }

        var defaultReport = agg.BuildReport(ticksSampled: 10, sampledElapsedMs: 500.0);
        var maxReport = agg.BuildReport(ticksSampled: 10, sampledElapsedMs: 500.0, topN: 100);
        var customReport = agg.BuildReport(ticksSampled: 10, sampledElapsedMs: 500.0, topN: 5);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(defaultReport.TotalTrackedMethods, Is.EqualTo(40));
            Assert.That(defaultReport.TopMethods, Has.Count.EqualTo(MethodProfileAggregator.DefaultTopN));
            Assert.That(defaultReport.TopMethods[0].Symbol, Is.EqualTo("Mod40.Comp.CompTick"));

            Assert.That(maxReport.TopMethods, Has.Count.EqualTo(MethodProfileAggregator.MaxTopN));
            Assert.That(customReport.TopMethods, Has.Count.EqualTo(5));
            Assert.That(MethodProfileAggregator.ClampTopN(0), Is.EqualTo(10));
            Assert.That(MethodProfileAggregator.ClampTopN(99), Is.EqualTo(25));
        }
    }

    [Test]
    public void AttributionResolver_resolves_package_id_harmony_owner_vanilla_and_filters_framework_assemblies()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MyCoolMod"] = "author.mycoolmod",
            ["Ludeon.Core"] = "ludeon.rimworld",
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(MethodAttributionResolver.ResolveMod("MyCoolMod", map), Is.EqualTo("author.mycoolmod"));
            Assert.That(MethodAttributionResolver.ResolveMod("UnmappedAsm", map, "harmony.owner.id"), Is.EqualTo("harmony.owner.id"));
            Assert.That(MethodAttributionResolver.ResolveMod("Assembly-CSharp", map), Is.EqualTo("ludeon.rimworld"));
            Assert.That(MethodAttributionResolver.ResolveMod("UnityEngine.CoreModule", map), Is.EqualTo("ludeon.rimworld"));
            Assert.That(MethodAttributionResolver.ResolveMod("StandaloneMod", map), Is.EqualTo("StandaloneMod"));
            Assert.That(MethodAttributionResolver.ResolveMod(null, map), Is.EqualTo("unknown"));

            Assert.That(MethodAttributionResolver.IsModAssemblyName("MyCoolMod", map), Is.True);
            Assert.That(MethodAttributionResolver.IsModAssemblyName("Assembly-CSharp", map), Is.False);
            Assert.That(MethodAttributionResolver.IsModAssemblyName("System.Private.CoreLib", map), Is.False);
            Assert.That(MethodAttributionResolver.IsModAssemblyName("0Harmony", map), Is.False);
            Assert.That(MethodAttributionResolver.IsModAssemblyName("Subcore.Link", map), Is.False);
        }
    }

    [Test]
    public void ReflectionHarmonyMethodPatcher_measures_live_calls_allocations_and_unpatches_cleanly()
    {
        const string sampleOwner = "subcore.tests.sample-mod";
        const string profilerId = "subcore.tests.profiler-session";
        var modHarmony = new Harmony(sampleOwner);

        var targetMethod = typeof(SampleTickTarget).GetMethod(
            nameof(SampleTickTarget.CompTick),
            BindingFlags.Public | BindingFlags.Instance)!;
        var patchMethod = typeof(SampleHarmonyPatch).GetMethod(
            nameof(SampleHarmonyPatch.Postfix),
            BindingFlags.Public | BindingFlags.Static)!;

        try
        {
            modHarmony.Patch(targetMethod, postfix: new HarmonyMethod(patchMethod));

            // Verify reflection discovery finds our active Harmony patch method.
            var discovered = ReflectionHarmonyMethodPatcher.DiscoverActiveHarmonyPatchMethods(
                typeof(Harmony),
                excludeHarmonyId: profilerId);
            Assert.That(discovered.Any(d => d.PatchMethod == patchMethod && d.Owner == sampleOwner), Is.True);

            var agg = new MethodProfileAggregator();
            var targets = new List<(MethodBase Method, string Symbol, string Mod)>
            {
                (targetMethod, MethodAttributionResolver.FormatSymbol(targetMethod), "author.tickmod"),
                (patchMethod, MethodAttributionResolver.FormatSymbol(patchMethod), sampleOwner),
            };

            var target = new SampleTickTarget();
            MethodProfileResult report;
            using (var patcher = ReflectionHarmonyMethodPatcher.Start(agg, targets, harmonyId: profilerId))
            {
                Assert.That(patcher.HarmonyAvailable, Is.True);
                Assert.That(patcher.PatchedCount, Is.EqualTo(2));

                for (var i = 0; i < 20; i++)
                    target.CompTick();

                report = agg.BuildReport(ticksSampled: 20, sampledElapsedMs: 50.0, windowAllocatedBytes: 128_000);
            }

            // Clean unpatching: no patches remain under profilerId, and subsequent calls are NOT recorded.
            Assert.That(Harmony.HasAnyPatches(profilerId), Is.False);
            Assert.That(Harmony.HasAnyPatches(sampleOwner), Is.True, "Mod's own Harmony patch must remain intact.");

            var callsBeforeExtra = report.TopMethods.First(m => m.Symbol.EndsWith(".CompTick", StringComparison.Ordinal)).Calls;
            for (var i = 0; i < 10; i++)
                target.CompTick();
            var reportAfterDispose = agg.BuildReport(ticksSampled: 20, sampledElapsedMs: 50.0);
            var callsAfterExtra = reportAfterDispose.TopMethods.First(m => m.Symbol.EndsWith(".CompTick", StringComparison.Ordinal)).Calls;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(callsBeforeExtra, Is.EqualTo(20));
                Assert.That(callsAfterExtra, Is.EqualTo(20), "Zero recording after profiler disposal.");

                var compEntry = report.TopMethods.First(m => m.Symbol.EndsWith(".CompTick", StringComparison.Ordinal));
                Assert.That(compEntry.Mod, Is.EqualTo("author.tickmod"));
                Assert.That(compEntry.BytesPerTick, Is.GreaterThan(0.0));
                Assert.That(compEntry.MeanMs, Is.GreaterThanOrEqualTo(0.0));
                Assert.That(compEntry.P99Ms, Is.GreaterThanOrEqualTo(0.0));

                var patchEntry = report.TopMethods.First(m => m.Symbol.EndsWith(".Postfix", StringComparison.Ordinal));
                Assert.That(patchEntry.Mod, Is.EqualTo(sampleOwner));
                Assert.That(patchEntry.Calls, Is.EqualTo(20));
            }
        }
        finally
        {
            modHarmony.UnpatchAll(sampleOwner);
            new Harmony(profilerId).UnpatchAll(profilerId);
        }
    }

    [Test]
    public void ScenarioParser_and_Evaluator_support_max_method_ms_max_alloc_bytes_per_tick_and_min_tps()
    {
        const string yaml = """
            name: perf-budget-scenario
            allow_errors: true
            assertions:
              - metric: max_method_ms
                max: 2.0
                label: "Worst method under 2ms"
              - metric: max_method_ms
                target: MyMod.HeavyComp.CompTick
                max: 1.5
              - metric: max_alloc_bytes_per_tick
                max: 2048
              - metric: max_alloc_bytes_per_tick
                target: MyMod.LightComp.CompTick
                max: 256
              - metric: min_tps
                min: 45
            """;

        var scenario = ScenarioParser.Parse(yaml);
        Assert.That(scenario.Assertions, Has.Count.EqualTo(5));

        var passingProfile = new MethodProfileResult(
            Enabled: true,
            Mode: "harmony_and_components",
            InstrumentedCount: 2,
            TotalTrackedMethods: 2,
            TicksSampled: 60,
            SampledElapsedMs: 1000.0,
            AttributedTotalMs: 90.0,
            UnattributedMs: 910.0,
            UnattributedPct: 91.0,
            UnattributedBytesPerTick: 500.0,
            UnattributedSummary: "Unattributed/vanilla: 910.00 ms (91.0% of 1000.00 ms), 500 B/tick",
            TopMethods:
            [
                new MethodProfileEntry("MyMod.HeavyComp.CompTick", "author.mymod", 60, 1.25, 1.9, 75.0, 1024.0),
                new MethodProfileEntry("MyMod.LightComp.CompTick", "author.mymod", 60, 0.25, 0.4, 15.0, 128.0),
            ]);

        var passingSnapshot = CreateSnapshot(minTps: 52.0, methodProfile: passingProfile);
        var passingResults = ScenarioAssertionEvaluator.Evaluate(scenario, passingSnapshot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(passingResults, Has.Count.EqualTo(5));
            Assert.That(passingResults.All(r => r.Passed), Is.True,
                string.Join("\n", passingResults.Select(r => r.Summary)));
        }

        var failingProfile = passingProfile with
        {
            TopMethods =
            [
                new MethodProfileEntry("MyMod.HeavyComp.CompTick", "author.mymod", 60, 2.75, 4.1, 165.0, 4096.0),
                new MethodProfileEntry("MyMod.LightComp.CompTick", "author.mymod", 60, 0.25, 0.4, 15.0, 512.0),
            ],
        };

        var failingSnapshot = CreateSnapshot(minTps: 28.5, methodProfile: failingProfile);
        var failingResults = ScenarioAssertionEvaluator.Evaluate(scenario, failingSnapshot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failingResults, Has.Count.EqualTo(5));
            Assert.That(failingResults.All(r => !r.Passed), Is.True,
                string.Join("\n", failingResults.Select(r => r.Summary)));
        }

        // Missing method profile must fail method perf assertions rather than silently passing with 0.
        var missingProfileSnapshot = CreateSnapshot(minTps: 60.0, methodProfile: null);
        var missingResults = ScenarioAssertionEvaluator.Evaluate(scenario, missingProfileSnapshot);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(missingResults[0].Passed, Is.False);
            Assert.That(missingResults[2].Passed, Is.False);
            Assert.That(missingResults[4].Passed, Is.True);
        }
    }

    [Test]
    public void Evaluator_fails_method_perf_assertions_when_profiling_degraded_instead_of_passing_with_zero()
    {
        const string yaml = """
            name: degraded-profile-scenario
            allow_errors: true
            assertions:
              - metric: max_method_ms
                max: 2.0
              - metric: max_method_ms
                target: MyMod.HeavyComp.CompTick
                max: 1.5
              - metric: max_alloc_bytes_per_tick
                max: 2048
              - metric: max_alloc_bytes_per_tick
                target: MyMod.HeavyComp.CompTick
                max: 512
              - metric: min_tps
                min: 45
            """;

        var scenario = ScenarioParser.Parse(yaml);
        const string degradationNote = "Harmony is not loaded; degraded to window-only timing.";

        var degradedProfile = new MethodProfileResult(
            Enabled: true,
            Mode: "components_only",
            InstrumentedCount: 0,
            TotalTrackedMethods: 0,
            TicksSampled: 60,
            SampledElapsedMs: 1000.0,
            AttributedTotalMs: 0.0,
            UnattributedMs: 1000.0,
            UnattributedPct: 100.0,
            UnattributedBytesPerTick: 100.0,
            UnattributedSummary: "Unattributed/vanilla: 1000.00 ms (100.0% of 1000.00 ms), 100 B/tick",
            TopMethods: [],
            Note: degradationNote,
            MaxMeanMs: 0.0,
            MaxBytesPerTick: 0.0);

        var degradedResults = ScenarioAssertionEvaluator.Evaluate(
            scenario,
            CreateSnapshot(minTps: 60.0, methodProfile: degradedProfile));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(degradedResults, Has.Count.EqualTo(5));
            Assert.That(degradedResults[0].Passed, Is.False);
            Assert.That(degradedResults[0].Actual, Is.EqualTo(degradationNote));
            Assert.That(degradedResults[1].Passed, Is.False);
            Assert.That(degradedResults[1].Actual, Is.EqualTo(degradationNote));
            Assert.That(degradedResults[2].Passed, Is.False);
            Assert.That(degradedResults[2].Actual, Is.EqualTo(degradationNote));
            Assert.That(degradedResults[3].Passed, Is.False);
            Assert.That(degradedResults[3].Actual, Is.EqualTo(degradationNote));
            Assert.That(degradedResults[4].Passed, Is.True);
        }

        // Healthy empty profile (instrumented > 0, no note) still evaluates to 0.0 and passes.
        var healthyEmptyProfile = degradedProfile with { InstrumentedCount = 3, Note = null };
        var healthyResults = ScenarioAssertionEvaluator.Evaluate(
            scenario,
            CreateSnapshot(minTps: 60.0, methodProfile: healthyEmptyProfile));

        Assert.That(healthyResults.All(r => r.Passed), Is.True,
            string.Join("\n", healthyResults.Select(r => r.Summary)));
    }

    [Test]
    public void Unscoped_method_perf_assertions_catch_outliers_outside_top_n_by_total_ms()
    {
        var agg = new MethodProfileAggregator(stopwatchFrequency: 1_000_000);

        // 10 frequent methods dominate TotalMs (100 calls * 0.5 ms = 50.0 ms total, low mean, low alloc).
        for (var i = 1; i <= 10; i++)
        {
            var slot = agg.RegisterMethod($"BusyMod.Comp{i}.CompTick", $"author.busy{i}");
            for (var c = 0; c < 100; c++)
                agg.RecordSample(slot, elapsedStopwatchTicks: 500, allocatedBytes: 10);
        }

        // Outlier 1: Rare slow method (1 call * 12.0 ms = 12.0 ms total -> outside top-10 by TotalMs!).
        var slowRareSlot = agg.RegisterMethod("RareSlowMod.Burst.Run", "author.rareslow");
        agg.RecordSample(slowRareSlot, elapsedStopwatchTicks: 12_000, allocatedBytes: 64);

        // Outlier 2: High allocator with tiny TotalMs (1 call * 0.1 ms = 0.1 ms total, 100,000 B over 10 ticks = 10,000 B/tick).
        var heavyAllocSlot = agg.RegisterMethod("LeakyMod.Cache.Rebuild", "author.leaky");
        agg.RecordSample(heavyAllocSlot, elapsedStopwatchTicks: 100, allocatedBytes: 100_000);

        var report = agg.BuildReport(ticksSampled: 10, sampledElapsedMs: 600.0, topN: 10);

        // Round-trip through JSON with LinkProtocol.JsonOptions to verify snake_case serialization and parsing.
        var json = JsonSerializer.Serialize(new { method_profile = report }, LinkProtocol.JsonOptions);
        using var doc = JsonDocument.Parse(json);
        var parsed = MethodProfileFormatter.TryParseFromPerfJson(doc.RootElement);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.TotalTrackedMethods, Is.EqualTo(12));
            Assert.That(report.TopMethods, Has.Count.EqualTo(10));
            Assert.That(report.TopMethods.Any(m => m.Symbol == "RareSlowMod.Burst.Run"), Is.False);
            Assert.That(report.TopMethods.Any(m => m.Symbol == "LeakyMod.Cache.Rebuild"), Is.False);

            Assert.That(report.MaxMeanMs, Is.EqualTo(12.0).Within(1e-4));
            Assert.That(report.MaxBytesPerTick, Is.EqualTo(10_000.0).Within(1e-2));

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.MaxMeanMs, Is.EqualTo(12.0).Within(1e-4));
            Assert.That(parsed.MaxBytesPerTick, Is.EqualTo(10_000.0).Within(1e-2));
        }

        var scenario = ScenarioParser.Parse("""
            name: outlier-budget-scenario
            allow_errors: true
            assertions:
              - metric: max_method_ms
                max: 5.0
              - metric: max_alloc_bytes_per_tick
                max: 1000
            """);

        var results = ScenarioAssertionEvaluator.Evaluate(
            scenario,
            CreateSnapshot(minTps: 60.0, methodProfile: parsed));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(results, Has.Count.EqualTo(2));
            Assert.That(results[0].Passed, Is.False, results[0].Summary);
            Assert.That(results[0].Actual, Is.EqualTo("12"));
            Assert.That(results[1].Passed, Is.False, results[1].Summary);
            Assert.That(results[1].Actual, Is.EqualTo("10000"));
        }
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task ScenarioRunner_automatically_requests_profile_methods_for_perf_assertions()
    {
        var perfRequests = new ConcurrentQueue<JsonElement?>();
        var socketPath = Path.Combine(_temp, "scenario-perf.sock");

        using var transport = new LinkSocketTransport(socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.Handshake)
            {
                return Task.FromResult<object?>(new LinkHandshakeResult(
                    LinkMarkers.ProtocolVersion,
                    LinkMarkers.LinkVersion,
                    "1.7.5028",
                    Environment.ProcessId,
                    "Playing",
                    true,
                    ["ludeon.rimworld"],
                    [LinkMethods.Handshake, LinkMethods.SimSetup, LinkMethods.StateOverview, LinkMethods.StateStoryteller, LinkMethods.StatePerf]));
            }

            if (req.Method == LinkMethods.StatePerf)
            {
                perfRequests.Enqueue(req.Params is { } p ? p.Clone() : null);
                return Task.FromResult<object?>(new
                {
                    current_tps = 59.5,
                    mean_tps = 59.0,
                    min_tps = 54.0,
                    target_tps = 60.0,
                    ticks_sampled = 60,
                    elapsed_ms = 1016.0,
                    method_profile = new MethodProfileResult(
                        Enabled: true,
                        Mode: "harmony_and_components",
                        InstrumentedCount: 4,
                        TotalTrackedMethods: 1,
                        TicksSampled: 60,
                        SampledElapsedMs: 1016.0,
                        AttributedTotalMs: 48.0,
                        UnattributedMs: 968.0,
                        UnattributedPct: 95.3,
                        UnattributedBytesPerTick: 256.0,
                        UnattributedSummary: "Unattributed/vanilla: 968.00 ms (95.3% of 1016.00 ms), 256 B/tick",
                        TopMethods:
                        [
                            new MethodProfileEntry("MyMod.HotComp.CompTick", "author.mymod", 60, 0.8, 1.1, 48.0, 512.0),
                        ]),
                });
            }

            return Task.FromResult<object?>(req.Method switch
            {
                LinkMethods.SimSetup => new { ok = true },
                LinkMethods.StateOverview => new
                {
                    ticks_game = 600,
                    colonist_count = 3,
                    wealth_total = 4000.0,
                    program_state = "Playing",
                },
                LinkMethods.StateStoryteller => new { storyteller_def = "Cassandra" },
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
            });
        });
        transport.HasCompletedStartup = true;
        transport.Start();

        var runner = new ScenarioRunner(async (_, _, options, ct) =>
        {
            var client = await LinkClient.ConnectAsync(socketPath, options.RpcTimeout, ct).ConfigureAwait(false);
            return new SimpleScenarioSession(client);
        });

        var scenario = ScenarioParser.Parse("""
            name: live-perf-scenario
            allow_errors: true
            assertions:
              - metric: max_method_ms
                target: MyMod.HotComp.CompTick
                max: 1.0
              - metric: max_alloc_bytes_per_tick
                max: 1024
              - metric: min_tps
                min: 50
            """);

        var report = await runner.RunAsync(scenario, mod: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, report.Error);
            Assert.That(perfRequests, Has.Count.EqualTo(1));
            var sentParams = perfRequests.First()!.Value;
            Assert.That(sentParams.GetProperty("profile_methods").GetBoolean(), Is.True);
            Assert.That(sentParams.GetProperty("top").GetInt32(), Is.EqualTo(MethodProfileAggregator.MaxTopN));
            Assert.That(report.Runs[0].Assertions.All(a => a.Passed), Is.True);
        }
    }

    [Test]
    [SupportedOSPlatform("linux")]
    public async Task LinkCommand_perf_forwards_profile_methods_and_top_and_formats_compact_table()
    {
        var socketPath = Path.Combine(_temp, "cli-perf.sock");
        JsonElement? capturedPerfParams = null;

        using var transport = new LinkSocketTransport(socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.Handshake)
            {
                return Task.FromResult<object?>(new LinkHandshakeResult(
                    LinkMarkers.ProtocolVersion,
                    LinkMarkers.LinkVersion,
                    "1.7.5028",
                    Environment.ProcessId,
                    "Playing",
                    true,
                    ["ludeon.rimworld"],
                    [LinkMethods.Handshake, LinkMethods.StatePerf]));
            }

            if (req.Method == LinkMethods.StatePerf)
            {
                capturedPerfParams = req.Params is { } p ? p.Clone() : null;
                return Task.FromResult<object?>(new
                {
                    current_tps = 60.0,
                    mean_tps = 59.8,
                    min_tps = 57.5,
                    target_tps = 60.0,
                    ticks_sampled = 60,
                    elapsed_ms = 1003.3,
                    time_speed = "Normal",
                    memory = new
                    {
                        managed_mb = 412.5,
                        working_set_mb = 1024.0,
                        gc_gen0 = 12,
                        gc_gen1 = 4,
                        gc_gen2 = 1,
                    },
                    method_profile = new MethodProfileResult(
                        Enabled: true,
                        Mode: "harmony_and_components",
                        InstrumentedCount: 10,
                        TotalTrackedMethods: 1,
                        TicksSampled: 60,
                        SampledElapsedMs: 1003.3,
                        AttributedTotalMs: 129.0,
                        UnattributedMs: 874.3,
                        UnattributedPct: 87.1,
                        UnattributedBytesPerTick: 2048.0,
                        UnattributedSummary: "Unattributed/vanilla: 874.30 ms (87.1% of 1003.30 ms), 2048 B/tick",
                        TopMethods:
                        [
                            new MethodProfileEntry("MyMod.HeavyComp.CompTick", "author.mymod", 60, 2.15, 3.42, 129.0, 1024.0),
                        ]),
                });
            }

            throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'.");
        });
        transport.HasCompletedStartup = true;
        transport.Start();

        var root = new RootCommand("Test root");
        root.Options.Add(new Option<bool>("--json") { Recursive = true });
        root.Subcommands.Add(LinkCommand.Create());

        var originalOut = Console.Out;
        using var outWriter = new StringWriter();
        Console.SetOut(outWriter);
        int exitCode;
        try
        {
            exitCode = await root.Parse(
                ["link", "--socket", socketPath, "perf", "--ticks", "60", "--profile-methods", "--top", "5"])
                .InvokeAsync();
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        var output = outWriter.ToString();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0));
            Assert.That(capturedPerfParams.HasValue, Is.True);
            Assert.That(capturedPerfParams!.Value.GetProperty("profile_methods").GetBoolean(), Is.True);
            Assert.That(capturedPerfParams.Value.GetProperty("top").GetInt32(), Is.EqualTo(5));
            Assert.That(output, Does.Contain("SYMBOL"));
            Assert.That(output, Does.Contain("MyMod.HeavyComp.CompTick"));
            Assert.That(output, Does.Contain("author.mymod"));
            Assert.That(output, Does.Contain("Unattributed/vanilla:"));
        }

        // Also verify MCP LinkReadTool forwards profile_methods and limit->top cleanly.
        capturedPerfParams = null;
        var host = new HostEnvironment(_temp, _ => null);
        var tool = new LinkReadTool(host);
        var mcpJson = await tool.LinkRead(
            action: "perf",
            socket: socketPath,
            ticks: 30,
            limit: 7,
            profile_methods: true);

        using var mcpDoc = JsonDocument.Parse(mcpJson);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mcpDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, mcpJson);
            Assert.That(capturedPerfParams.HasValue, Is.True);
            Assert.That(capturedPerfParams!.Value.GetProperty("sample_ticks").GetInt32(), Is.EqualTo(30));
            Assert.That(capturedPerfParams.Value.GetProperty("profile_methods").GetBoolean(), Is.True);
            Assert.That(capturedPerfParams.Value.GetProperty("top").GetInt32(), Is.EqualTo(7));
        }
    }

    private static ScenarioGameSnapshot CreateSnapshot(double minTps, MethodProfileResult? methodProfile) =>
        new(
            Seed: "perf-seed",
            ProgramState: "Playing",
            TicksElapsed: 600,
            DaysElapsed: 0.01,
            ColonistCount: 3,
            Wealth: 10_000.0,
            MeanTps: 60.0,
            MinTps: minTps,
            LogErrorCount: 0,
            LogWarningCount: 0,
            PawnCountsByFilter: new Dictionary<string, int>(),
            ThingCountsByDef: new Dictionary<string, int>(),
            IncidentCountsByDef: new Dictionary<string, int>(),
            DefFieldValues: new Dictionary<string, string>(),
            RecentErrors: [],
            MethodProfile: methodProfile);

    private sealed class SimpleScenarioSession(LinkClient client) : IScenarioSession
    {
        public LinkClient Client { get; } = client;
        public (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts() => (0, 0, []);
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    private sealed class SampleTickTarget
    {
        public int Counter { get; private set; }
        public byte[]? LastBuffer { get; private set; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void CompTick()
        {
            Counter++;
            LastBuffer = new byte[2048];
        }
    }

    private static class SampleHarmonyPatch
    {
        public static int PatchCalls;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Postfix()
        {
            PatchCalls++;
        }
    }
}
