using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Logs;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Core.Scenarios;

public sealed record ScenarioRunOptions(
    string? Profile = null,
    bool UseRunningGame = false,
    bool KeepGameOpen = false,
    bool Headless = true,
    bool? StorytellerOnlyOverride = null,
    IReadOnlyList<string>? SeedOverrides = null,
    int? RepeatOverride = null,
    TimeSpan? RpcTimeout = null);

public interface IScenarioSession : IAsyncDisposable
{
    LinkClient Client { get; }

    (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts();
}

public sealed class ScenarioRunner
{
    private static readonly TimeSpan DefaultRpcTimeout = TimeSpan.FromSeconds(15);

    private static readonly HashSet<string> StringTypedStepParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "def",
        "kind",
        "faction",
        "stuff",
        "quality",
        "action",
        "target",
        "damage_def",
        "hediff",
        "name",
        "save_name",
        "seed",
        "storyteller",
        "difficulty",
    };

    private readonly Func<ScenarioDefinition, string, ModRepo?, ScenarioRunOptions, CancellationToken, Task<IScenarioSession>> _sessionFactory;
    private readonly Action<string> _warn;

    public ScenarioRunner(
        HostEnvironment host,
        SubcoreConfig config,
        PathResolver paths,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(paths);

        _warn = warn ?? (_ => { });
        _sessionFactory = (scenario, seed, mod, options, ct) =>
            CreateDefaultSessionAsync(host, config, paths, _warn, scenario, seed, mod, options, ct);
    }

    public ScenarioRunner(
        Func<ScenarioDefinition, string, ScenarioRunOptions, CancellationToken, Task<IScenarioSession>> sessionFactory,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(sessionFactory);

        _warn = warn ?? (_ => { });
        _sessionFactory = (scenario, seed, _, options, ct) =>
            sessionFactory(scenario, seed, options, ct);
    }

    public Task<ScenarioRunReport> RunFileAsync(
        string path,
        ModRepo? mod,
        ScenarioRunOptions? options = null,
        CancellationToken ct = default)
    {
        var scenario = ScenarioParser.ParseFile(path);
        return RunAsync(scenario, mod, options, ct);
    }

    public async Task<ScenarioRunReport> RunAsync(
        ScenarioDefinition scenario,
        ModRepo? mod,
        ScenarioRunOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        options ??= new ScenarioRunOptions();

        var seeds = ExpandSeeds(scenario, options);
        var runs = new List<ScenarioSeedResult>(seeds.Count);
        var totalWatch = Stopwatch.StartNew();

        foreach (var seed in seeds)
        {
            ct.ThrowIfCancellationRequested();
            var result = await RunSingleSeedAsync(scenario, seed, mod, options, ct).ConfigureAwait(false);
            runs.Add(result);
        }

        totalWatch.Stop();
        var passedCount = runs.Count(r => r.Passed);
        var failedCount = runs.Count - passedCount;

        return new ScenarioRunReport(
            Ok: failedCount == 0 && runs.Count > 0,
            ScenarioName: scenario.Name,
            SourcePath: scenario.SourcePath,
            TotalWallSeconds: Math.Round(totalWatch.Elapsed.TotalSeconds, 4),
            SeedsRun: runs.Count,
            SeedsPassed: passedCount,
            SeedsFailed: failedCount,
            Runs: runs,
            Error: failedCount > 0 ? $"{failedCount} of {runs.Count} seed(s) failed." : null);
    }

    private async Task<ScenarioSeedResult> RunSingleSeedAsync(
        ScenarioDefinition scenario,
        string seed,
        ModRepo? mod,
        ScenarioRunOptions options,
        CancellationToken ct)
    {
        var seedWatch = Stopwatch.StartNew();
        using var seedTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (scenario.MaxWallSeconds > 0)
        {
            seedTimeoutCts.CancelAfter(TimeSpan.FromSeconds(scenario.MaxWallSeconds));
        }

        var seedCt = seedTimeoutCts.Token;
        var rpcTimeout = options.RpcTimeout ?? DefaultRpcTimeout;

        try
        {
            await using var session = await _sessionFactory(scenario, seed, mod, options, seedCt).ConfigureAwait(false);

            await ExecuteSimSetupAsync(session.Client, scenario, seed, rpcTimeout, seedCt).ConfigureAwait(false);
            await ExecuteSetupStepsAsync(session.Client, scenario, seed, options, rpcTimeout, seedCt).ConfigureAwait(false);

            var advanceMetrics = await ExecuteSimAdvanceIfNeededAsync(
                session.Client,
                scenario,
                seed,
                options,
                seedCt).ConfigureAwait(false);

            if (advanceMetrics.TimedOut)
            {
                seedWatch.Stop();
                var (errCount, _, _, logReadError) = SafeReadLogCounts(session, _warn);
                var timeoutError = $"sim.advance timed out after {advanceMetrics.TicksAdvanced} ticks ({advanceMetrics.WallSeconds:F2}s).";
                return new ScenarioSeedResult(
                    Seed: seed,
                    Passed: false,
                    WallSeconds: Math.Round(seedWatch.Elapsed.TotalSeconds, 4),
                    TicksElapsed: advanceMetrics.TicksAdvanced,
                    DaysElapsed: advanceMetrics.DaysAdvanced,
                    MeanTps: advanceMetrics.MeanTps,
                    LogErrors: errCount,
                    Assertions: [],
                    KeyNumbers: BuildAdvanceKeyNumbers(advanceMetrics, errCount),
                    Error: logReadError is null ? timeoutError : $"{timeoutError} {logReadError}");
            }

            var (snapshot, snapshotLogReadError) = await CollectSnapshotAsync(
                session,
                scenario,
                seed,
                advanceMetrics,
                rpcTimeout,
                seedCt).ConfigureAwait(false);

            var assertionResults = ScenarioAssertionEvaluator.Evaluate(scenario, snapshot);
            var allPassed = assertionResults.All(a => a.Passed);
            seedWatch.Stop();

            return new ScenarioSeedResult(
                Seed: seed,
                Passed: allPassed,
                WallSeconds: Math.Round(seedWatch.Elapsed.TotalSeconds, 4),
                TicksElapsed: snapshot.TicksElapsed,
                DaysElapsed: snapshot.DaysElapsed,
                MeanTps: snapshot.MeanTps,
                LogErrors: snapshot.LogErrorCount,
                Assertions: assertionResults,
                KeyNumbers: BuildSnapshotKeyNumbers(snapshot),
                Error: allPassed ? null : snapshotLogReadError ?? "One or more scenario assertions failed.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            seedWatch.Stop();
            return new ScenarioSeedResult(
                Seed: seed,
                Passed: false,
                WallSeconds: Math.Round(seedWatch.Elapsed.TotalSeconds, 4),
                TicksElapsed: 0,
                DaysElapsed: 0,
                MeanTps: 0,
                LogErrors: 0,
                Assertions: [],
                KeyNumbers: new Dictionary<string, object?>(),
                Error: $"Seed '{seed}' exceeded max_wall_seconds ({scenario.MaxWallSeconds}s).");
        }
        catch (Exception ex)
        {
            seedWatch.Stop();
            return new ScenarioSeedResult(
                Seed: seed,
                Passed: false,
                WallSeconds: Math.Round(seedWatch.Elapsed.TotalSeconds, 4),
                TicksElapsed: 0,
                DaysElapsed: 0,
                MeanTps: 0,
                LogErrors: 0,
                Assertions: [],
                KeyNumbers: new Dictionary<string, object?>(),
                Error: ex.Message);
        }
    }

    private static IReadOnlyList<string> ExpandSeeds(ScenarioDefinition scenario, ScenarioRunOptions options)
    {
        if (options.SeedOverrides is { Count: > 0 })
        {
            return options.SeedOverrides;
        }

        if (options.RepeatOverride is { } repeatOverride)
        {
            return (scenario with { Repeat = Math.Max(1, repeatOverride) }).ExpandSeeds();
        }

        return scenario.ExpandSeeds();
    }

    private static async Task ExecuteSimSetupAsync(
        LinkClient client,
        ScenarioDefinition scenario,
        string seed,
        TimeSpan rpcTimeout,
        CancellationToken ct)
    {
        var request = new SimSetupRequest(
            Seed: seed,
            Storyteller: string.IsNullOrWhiteSpace(scenario.Storyteller) ? null : scenario.Storyteller,
            Difficulty: string.IsNullOrWhiteSpace(scenario.Difficulty) ? null : scenario.Difficulty,
            ClearWeather: true,
            MuteAudio: true);

        await client.CallAsync(LinkMethods.SimSetup, request, rpcTimeout, ct).ConfigureAwait(false);
    }

    private static async Task ExecuteSetupStepsAsync(
        LinkClient client,
        ScenarioDefinition scenario,
        string seed,
        ScenarioRunOptions options,
        TimeSpan rpcTimeout,
        CancellationToken ct)
    {
        foreach (var step in scenario.Setup)
        {
            var normalizedType = step.Type.Trim().ToLowerInvariant();
            var method = normalizedType switch
            {
                "spawn" => LinkMethods.ActSpawn,
                "incident" => LinkMethods.ActIncident,
                "time" => LinkMethods.ActTime,
                "pawn" => LinkMethods.ActPawn,
                "dev_action" => LinkMethods.ActDevAction,
                "save_and_reload" or "save_reload" => LinkMethods.ActSaveReload,
                "advance" => LinkMethods.SimAdvance,
                _ => throw new SubcoreException($"Unsupported scenario setup step type '{step.Type}'."),
            };

            var stepParams = ConvertStepParams(step.Params);
            if (normalizedType == "advance")
            {
                stepParams.TryAdd("seed", seed);
                stepParams.TryAdd("storyteller_only", options.StorytellerOnlyOverride ?? scenario.StorytellerOnlyMode);
            }

            await client.CallAsync(method, stepParams, rpcTimeout, ct).ConfigureAwait(false);
        }
    }

    private static async Task<AdvanceMetrics> ExecuteSimAdvanceIfNeededAsync(
        LinkClient client,
        ScenarioDefinition scenario,
        string seed,
        ScenarioRunOptions options,
        CancellationToken ct)
    {
        var runTicks = scenario.EffectiveRunTicks;
        if (runTicks <= 0)
        {
            return new AdvanceMetrics();
        }

        var storytellerOnly = options.StorytellerOnlyOverride ?? scenario.StorytellerOnlyMode;
        var maxWallSeconds = scenario.MaxWallSeconds > 0 ? scenario.MaxWallSeconds : 180;
        var advanceTimeout = options.RpcTimeout ?? TimeSpan.FromSeconds(Math.Max(maxWallSeconds + 15, 30));

        var request = new SimAdvanceRequest(
            Ticks: runTicks,
            Seed: seed,
            StorytellerOnly: storytellerOnly,
            MaxWallSeconds: maxWallSeconds);

        var result = await client.CallAsync(LinkMethods.SimAdvance, request, advanceTimeout, ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object)
        {
            return new AdvanceMetrics();
        }

        var parsed = result.Deserialize<SimAdvanceResponse>(LinkProtocol.JsonOptions);
        if (parsed is null)
        {
            return new AdvanceMetrics();
        }

        var incidentCounts = parsed.IncidentCounts is not null
            ? new Dictionary<string, int>(parsed.IncidentCounts, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        return new AdvanceMetrics
        {
            Executed = true,
            TimedOut = parsed.TimedOut,
            TicksAdvanced = parsed.TicksAdvanced,
            DaysAdvanced = parsed.DaysAdvanced,
            TicksGame = parsed.TicksGame,
            WallSeconds = parsed.WallSeconds,
            MeanTps = parsed.MeanTps,
            MinTps = parsed.MinTps,
            IncidentCounts = incidentCounts,
        };
    }

    private async Task<(ScenarioGameSnapshot Snapshot, string? LogReadError)> CollectSnapshotAsync(
        IScenarioSession session,
        ScenarioDefinition scenario,
        string seed,
        AdvanceMetrics advance,
        TimeSpan rpcTimeout,
        CancellationToken ct)
    {
        var client = session.Client;

        var overview = await client.CallAsync(LinkMethods.StateOverview, parameters: null, rpcTimeout, ct)
            .ConfigureAwait(false);
        var storyteller = await client.CallAsync(LinkMethods.StateStoryteller, parameters: null, rpcTimeout, ct)
            .ConfigureAwait(false);

        var pawnCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in GetDistinctTargets(scenario.Assertions, "pawns", defaultTarget: "colonists"))
        {
            var pawnsResult = await client.CallAsync(
                    LinkMethods.StatePawns,
                    new { filter = target, limit = 100 },
                    rpcTimeout,
                    ct)
                .ConfigureAwait(false);
            pawnCounts[target] = ReadTotalCount(pawnsResult);
        }

        var thingCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in GetDistinctTargets(scenario.Assertions, "things", defaultTarget: ""))
        {
            object parameters = string.IsNullOrWhiteSpace(target)
                ? new { limit = 100 }
                : new { def = target, limit = 100 };
            var thingsResult = await client.CallAsync(LinkMethods.StateThings, parameters, rpcTimeout, ct)
                .ConfigureAwait(false);
            thingCounts[target] = ReadTotalCount(thingsResult);
        }

        var defFieldValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in GetDistinctTargets(scenario.Assertions, "def_field", defaultTarget: null))
        {
            var (defType, defName, fieldPath) = ParseDefTarget(target);
            var defRequest = new StateDefRequest(
                DefName: defName,
                DefType: string.IsNullOrWhiteSpace(defType) ? null : defType,
                Field: string.IsNullOrWhiteSpace(fieldPath) ? null : fieldPath);

            var defResult = await client.CallAsync(LinkMethods.StateDef, defRequest, rpcTimeout, ct)
                .ConfigureAwait(false);
            if (defResult.ValueKind == JsonValueKind.Object
                && defResult.Deserialize<StateDefFieldResult>(LinkProtocol.JsonOptions) is { Value: JsonElement valueElem })
            {
                defFieldValues[target] = JsonValueToString(valueElem);
            }
        }

        var incidentCounts = new Dictionary<string, int>(advance.IncidentCounts, StringComparer.OrdinalIgnoreCase);
        MergeStorytellerIncidents(storyteller, incidentCounts);

        var meanTps = advance.MeanTps;
        var minTps = advance.MinTps;
        MethodProfileResult? methodProfile = null;

        var requiresMethodProfile = HasMethodPerfAssertions(scenario.Assertions);
        var requiresPerfSample = requiresMethodProfile
            || (!advance.Executed && HasTpsAssertions(scenario.Assertions));

        if (requiresPerfSample)
        {
            var perfRequest = new StatePerfRequest(
                SampleTicks: 60,
                ProfileMethods: requiresMethodProfile,
                Top: requiresMethodProfile ? MethodProfileAggregator.MaxTopN : MethodProfileAggregator.DefaultTopN);

            var perfResult = await client.CallAsync(LinkMethods.StatePerf, perfRequest, rpcTimeout, ct)
                .ConfigureAwait(false);
            var parsedPerf = perfResult.ValueKind == JsonValueKind.Object
                ? perfResult.Deserialize<StatePerfResponse>(LinkProtocol.JsonOptions)
                : null;
            methodProfile = parsedPerf?.MethodProfile ?? MethodProfileFormatter.TryParseFromPerfJson(perfResult);

            if (!advance.Executed && parsedPerf is not null)
            {
                meanTps = parsedPerf.MeanTps;
                minTps = parsedPerf.MinTps;
            }
        }

        var (logErrors, logWarnings, recentErrors, logReadError) = SafeReadLogCounts(session, _warn);
        var parsedOverview = overview.ValueKind == JsonValueKind.Object
            ? overview.Deserialize<StateOverviewResult>(LinkProtocol.JsonOptions)
            : null;

        var ticksElapsed = advance.Executed
            ? advance.TicksAdvanced
            : parsedOverview?.TicksGame ?? 0;
        var daysElapsed = advance.Executed && advance.DaysAdvanced > 0
            ? advance.DaysAdvanced
            : (double)ticksElapsed / ScenarioDefinition.TicksPerDay;
        var programState = parsedOverview?.ProgramState
            ?? client.HandshakeInfo?.ProgramState
            ?? "Playing";

        var snapshot = new ScenarioGameSnapshot(
            Seed: seed,
            ProgramState: programState,
            TicksElapsed: ticksElapsed,
            DaysElapsed: daysElapsed,
            ColonistCount: parsedOverview?.ColonistCount ?? 0,
            Wealth: Math.Round(parsedOverview?.WealthTotal ?? 0.0, 2),
            MeanTps: meanTps,
            MinTps: minTps,
            LogErrorCount: logErrors,
            LogWarningCount: logWarnings,
            PawnCountsByFilter: pawnCounts,
            ThingCountsByDef: thingCounts,
            IncidentCountsByDef: incidentCounts,
            DefFieldValues: defFieldValues,
            RecentErrors: recentErrors,
            MethodProfile: methodProfile);
        return (snapshot, logReadError);
    }

    private static bool HasMethodPerfAssertions(IReadOnlyList<ScenarioAssertion> assertions) =>
        assertions.Any(static a =>
            string.Equals(a.Metric, "max_method_ms", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.Metric, "max_alloc_bytes_per_tick", StringComparison.OrdinalIgnoreCase));

    private static bool HasTpsAssertions(IReadOnlyList<ScenarioAssertion> assertions) =>
        assertions.Any(static a =>
            string.Equals(a.Metric, "min_tps", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.Metric, "tps_min", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.Metric, "tps_mean", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> GetDistinctTargets(
        IReadOnlyList<ScenarioAssertion> assertions,
        string metric,
        string? defaultTarget)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assertion in assertions)
        {
            if (!string.Equals(assertion.Metric, metric, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = string.IsNullOrWhiteSpace(assertion.Target) ? defaultTarget : assertion.Target.Trim();
            if (target is not null && seen.Add(target))
            {
                yield return target;
            }
        }
    }

    private static (string? DefType, string DefName, string? FieldPath) ParseDefTarget(string target)
    {
        var parts = target.Split('.', 3, StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            3 => (parts[0], parts[1], parts[2]),
            2 => (null, parts[0], parts[1]),
            _ => (null, target, null),
        };
    }

    private static void MergeStorytellerIncidents(JsonElement storyteller, Dictionary<string, int> incidentCounts)
    {
        if (storyteller.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (TryGetPropertyIgnoreCase(storyteller, "incident_counts", out var countsProp)
            && countsProp.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in countsProp.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Number
                    && prop.Value.TryGetInt32(out var count)
                    && !incidentCounts.ContainsKey(prop.Name))
                {
                    incidentCounts[prop.Name] = count;
                }
            }
        }

        var parsedStoryteller = storyteller.Deserialize<StateStorytellerResult>(LinkProtocol.JsonOptions);
        if (parsedStoryteller?.LastFireTicks?.Items is { Count: > 0 } lastFireItems)
        {
            foreach (var item in lastFireItems)
            {
                if (!string.IsNullOrWhiteSpace(item.DefName) && !incidentCounts.ContainsKey(item.DefName))
                {
                    incidentCounts[item.DefName] = 1;
                }
            }
        }
    }

    private static Dictionary<string, object?> ConvertStepParams(IReadOnlyDictionary<string, string> rawParams)
    {
        var converted = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in rawParams)
        {
            if (StringTypedStepParams.Contains(key))
            {
                converted[key] = value;
                continue;
            }

            if (bool.TryParse(value, out var boolVal))
            {
                converted[key] = boolVal;
            }
            else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
            {
                converted[key] = intVal;
            }
            else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleVal))
            {
                converted[key] = doubleVal;
            }
            else
            {
                converted[key] = value;
            }
        }

        return converted;
    }

    private static (int Errors, int Warnings, IReadOnlyList<string> RecentErrors, string? LogReadError) SafeReadLogCounts(
        IScenarioSession session,
        Action<string> warn)
    {
        try
        {
            var (errors, warnings, recentErrors) = session.ReadLogCounts();
            return (errors, warnings, recentErrors, null);
        }
        catch (Exception ex)
        {
            var message = $"Failed to read scenario log counts: {ex.Message}";
            warn(message);
            return (1, 0, [message], message);
        }
    }

    private static Dictionary<string, object?> BuildSnapshotKeyNumbers(ScenarioGameSnapshot snapshot)
    {
        var numbers = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["colonists"] = snapshot.ColonistCount,
            ["wealth"] = snapshot.Wealth,
            ["ticks_elapsed"] = snapshot.TicksElapsed,
            ["days_elapsed"] = snapshot.DaysElapsed,
            ["mean_tps"] = snapshot.MeanTps,
            ["min_tps"] = snapshot.MinTps,
            ["log_errors"] = snapshot.LogErrorCount,
            ["log_warnings"] = snapshot.LogWarningCount,
        };

        if (snapshot.MethodProfile is { TopMethods.Count: > 0 } mp)
        {
            numbers["max_method_ms"] = mp.TopMethods.Max(static m => m.MeanMs);
            numbers["max_alloc_bytes_per_tick"] = mp.TopMethods.Max(static m => m.BytesPerTick);
        }

        return numbers;
    }

    private static Dictionary<string, object?> BuildAdvanceKeyNumbers(AdvanceMetrics advance, int logErrors) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ticks_elapsed"] = advance.TicksAdvanced,
            ["days_elapsed"] = advance.DaysAdvanced,
            ["mean_tps"] = advance.MeanTps,
            ["min_tps"] = advance.MinTps,
            ["log_errors"] = logErrors,
        };

    private static int ReadTotalCount(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        if (TryGetPropertyIgnoreCase(obj, "total", out var totalProp)
            && totalProp.ValueKind == JsonValueKind.Number
            && totalProp.TryGetInt32(out var total)
            && total >= 0)
        {
            return total;
        }

        if (TryGetPropertyIgnoreCase(obj, "items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            return items.GetArrayLength();
        }

        return 0;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string JsonValueToString(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => value.GetRawText(),
        };

    private static async Task<IScenarioSession> CreateDefaultSessionAsync(
        HostEnvironment host,
        SubcoreConfig config,
        PathResolver paths,
        Action<string> warn,
        ScenarioDefinition scenario,
        string seed,
        ModRepo? mod,
        ScenarioRunOptions options,
        CancellationToken ct)
    {
        if (options.UseRunningGame)
        {
            var client = await LinkClient.ConnectActiveAsync(host, options.Profile, options.RpcTimeout, ct)
                .ConfigureAwait(false);
            var activeGame = new RuntimeSessionStore(host).Read().ActiveGame;
            var playerLog = activeGame?.LogPath
                ?? TestProfile.Open(host, options.Profile ?? TestProfile.DefaultName, options.Headless).PlayerLog;
            return new DefaultScenarioSession(client, playerLog, launchedGame: null, keepGameOpen: true);
        }

        if (mod is null)
        {
            throw new SubcoreException(
                "A ModRepo is required to launch a scenario when UseRunningGame is false.");
        }

        var profileName = options.Profile ?? TestProfile.DefaultName;
        var launcher = new GameLauncher(host, config, paths, warn);
        var launchOptions = new LaunchOptions
        {
            Profile = profileName,
            Map = true,
            ShowWindow = !options.Headless,
            Restart = true,
        };

        var launched = await Task.Run(() => launcher.Launch(mod, launchOptions, ct), ct).ConfigureAwait(false);
        try
        {
            var client = !string.IsNullOrWhiteSpace(launched.SocketPath)
                ? await LinkClient.ConnectAsync(launched.SocketPath, options.RpcTimeout, ct).ConfigureAwait(false)
                : await LinkClient.ConnectActiveAsync(host, profileName, options.RpcTimeout, ct).ConfigureAwait(false);

            return new DefaultScenarioSession(client, launched.Profile.PlayerLog, launched, options.KeepGameOpen);
        }
        catch
        {
            if (!options.KeepGameOpen)
            {
                try
                {
                    await GameStopper.StopAsync(launched.Profile, launched.Pid).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            throw;
        }
    }

    private sealed class AdvanceMetrics
    {
        public bool Executed { get; init; }
        public bool TimedOut { get; init; }
        public int TicksAdvanced { get; init; }
        public double DaysAdvanced { get; init; }
        public int TicksGame { get; init; }
        public double WallSeconds { get; init; }
        public double MeanTps { get; init; }
        public double MinTps { get; init; }
        public Dictionary<string, int> IncidentCounts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class DefaultScenarioSession(
        LinkClient client,
        string playerLogPath,
        LaunchedGame? launchedGame,
        bool keepGameOpen) : IScenarioSession
    {
        public LinkClient Client { get; } = client;

        public (int Errors, int Warnings, IReadOnlyList<string> RecentErrors) ReadLogCounts()
        {
            var errors = 0;
            var warnings = 0;
            var recentErrors = new List<string>();

            if (!string.IsNullOrWhiteSpace(playerLogPath) && File.Exists(playerLogPath))
            {
                var reader = new LogReader(playerLogPath, new ModIndex([]));
                foreach (var entry in reader.Read(flush: true))
                {
                    if (entry.IsEngine)
                        continue;

                    if (entry.IsRootCause || entry.Severity >= LogSeverity.Error)
                    {
                        errors++;
                        if (recentErrors.Count < 10)
                            recentErrors.Add(entry.Message);
                    }
                    else if (entry.Severity == LogSeverity.Warning)
                    {
                        warnings++;
                    }
                }
            }

            return (errors, warnings, recentErrors);
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync().ConfigureAwait(false);

            if (launchedGame is not null && !keepGameOpen)
            {
                try
                {
                    await GameStopper.StopAsync(launchedGame.Profile, launchedGame.Pid).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
    }
}
