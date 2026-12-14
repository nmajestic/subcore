using System.Diagnostics;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>Auto-discovered Link command module for deterministic scenario setup and fast simulation.</summary>
internal sealed class FastSimCommandModule : ILinkCommandModule
{
    public void Register(LinkCommandRegistry registry)
    {
        registry.Register(LinkMethods.SimSetup, HandleSimSetup, requiresPlaying: true);
        registry.RegisterMultiTick(LinkMethods.SimAdvance, ctx => new SimAdvanceOperation(ctx), requiresPlaying: true);
    }

    private static object HandleSimSetup(LinkCommandContext ctx)
    {
        var rawSeed = ctx.GetString("seed");
        var seed = !string.IsNullOrWhiteSpace(rawSeed)
            ? rawSeed
            : (!string.IsNullOrWhiteSpace(Find.World?.info?.seedString)
                ? Find.World.info.seedString
                : "subcore");

        var seedHash = GenText.StableStringHash(seed);

        if (Find.World?.info is { } worldInfo)
            worldInfo.seedString = seed;

        var storytellerName = ctx.GetString("storyteller");
        if (!string.IsNullOrWhiteSpace(storytellerName))
        {
            var storytellerDef = DefDatabase<StorytellerDef>.GetNamedSilentFail(storytellerName);
            if (storytellerDef is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown StorytellerDef '{storytellerName}'.");
            }

            if (Find.Storyteller is not null)
            {
                try
                {
                    Find.Storyteller.def = storytellerDef;
                    Find.Storyteller.Notify_DefChanged();
                }
                catch (Exception ex)
                {
                    throw new LinkCommandException(
                        LinkErrorCodes.InternalError,
                        $"Failed to apply StorytellerDef '{storytellerName}': {ex.Message}");
                }
            }
        }

        var difficultyName = ctx.GetString("difficulty");
        if (!string.IsNullOrWhiteSpace(difficultyName))
        {
            var difficultyDef = DefDatabase<DifficultyDef>.GetNamedSilentFail(difficultyName);
            if (difficultyDef is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown DifficultyDef '{difficultyName}'.");
            }

            if (Find.Storyteller is not null)
            {
                Find.Storyteller.difficultyDef = difficultyDef;
                Find.Storyteller.difficulty = new Difficulty(difficultyDef);
            }
        }

        var clearWeather = ctx.GetBool("clear_weather", defaultValue: true);
        if (clearWeather && Find.CurrentMap?.weatherManager is { } weatherManager && WeatherDefOf.Clear is not null)
        {
            weatherManager.TransitionTo(WeatherDefOf.Clear);
        }

        var muteAudio = ctx.GetBool("mute_audio", defaultValue: true);
        if (muteAudio)
        {
            Prefs.VolumeMaster = 0f;
            AudioListener.volume = 0f;
        }

        var activeStoryteller = Find.Storyteller?.def?.defName;
        var activeDifficulty = Find.Storyteller?.difficultyDef?.defName;
        var ticksGame = Find.TickManager?.TicksGame ?? 0;
        var mapSize = Find.CurrentMap is { } map
            ? new { x = map.Size.x, z = map.Size.z }
            : null;

        return new
        {
            ok = true,
            seed,
            seed_hash = seedHash,
            storyteller = activeStoryteller,
            difficulty = activeDifficulty,
            ticks_game = ticksGame,
            map_size = mapSize,
            summary = $"Setup seed='{seed}' (hash={seedHash}), storyteller={activeStoryteller ?? "none"}, difficulty={activeDifficulty ?? "none"}, clear_weather={clearWeather}, mute_audio={muteAudio}.",
        };
    }

    private sealed class SimAdvanceOperation : ILinkMultiTickOperation
    {
        private const int StorytellerIntervalTicks = 1000;

        private static readonly FieldInfo? TicksGameIntField = typeof(TickManager).GetField(
            "ticksGameInt",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo? LastFireTicksField = typeof(StoryState).GetField(
            "lastFireTicks",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private readonly LinkCommandContext _ctx;
        private readonly string? _seed;
        private readonly int? _seedHash;
        private readonly bool _storytellerOnly;
        private readonly bool _executeIncidents;
        private readonly int _sliceMs;
        private readonly int _maxWallSeconds;
        private readonly int _ticksRequested;
        private readonly Stopwatch _totalWallWatch;
        private readonly Dictionary<string, int> _incidentCounts = new(StringComparer.Ordinal);
        private readonly Dictionary<IncidentDef, int> _lastFireTicksSnapshot = [];

        private int _ticksAdvanced;
        private int _intervalIndex;
        private double _minTps = double.MaxValue;

        public SimAdvanceOperation(LinkCommandContext ctx)
        {
            _ctx = ctx;

            var ticks = ctx.GetInt("ticks", 0);
            var days = ctx.GetDouble("days", 0);
            if (ticks <= 0 && days > 0)
            {
                var computed = Math.Round(days * GenDate.TicksPerDay);
                if (computed > int.MaxValue)
                {
                    throw new LinkCommandException(
                        LinkErrorCodes.InvalidParams,
                        $"Requested days ({days}) exceeds maximum supported ticks.");
                }

                ticks = (int)computed;
            }

            if (ticks <= 0)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    "Either 'ticks' (> 0) or 'days' (> 0) must be greater than zero.");
            }

            _ticksRequested = ticks;
            _storytellerOnly = ctx.GetBool("storyteller_only", defaultValue: false);
            _executeIncidents = ctx.GetBool("execute_incidents", defaultValue: false);
            _sliceMs = Math.Clamp(ctx.GetInt("slice_ms", 25), 5, 80);
            _maxWallSeconds = Math.Max(1, ctx.GetInt("max_wall_seconds", 180));

            var rawSeed = ctx.GetString("seed");
            if (!string.IsNullOrWhiteSpace(rawSeed))
            {
                _seed = rawSeed;
                _seedHash = GenText.StableStringHash(rawSeed);
            }

            SnapshotLastFireTicks();
            _totalWallWatch = Stopwatch.StartNew();
        }

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            _ctx.CancellationToken.ThrowIfCancellationRequested();

            if (_totalWallWatch.Elapsed.TotalSeconds >= _maxWallSeconds)
            {
                result = BuildResult(timedOut: true);
                return true;
            }

            var tickManager = Find.TickManager;
            if (tickManager is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.NotPlaying,
                    "TickManager is not available.");
            }

            var sliceWatch = Stopwatch.StartNew();
            var batchTicks = 0;

            while (_ticksAdvanced < _ticksRequested)
            {
                _ctx.CancellationToken.ThrowIfCancellationRequested();

                if (_totalWallWatch.Elapsed.TotalSeconds >= _maxWallSeconds)
                {
                    RecordBatchTps(batchTicks, sliceWatch.Elapsed.TotalSeconds);
                    result = BuildResult(timedOut: true);
                    return true;
                }

                if (_storytellerOnly)
                {
                    var stepTicks = Math.Min(StorytellerIntervalTicks, _ticksRequested - _ticksAdvanced);
                    StepStorytellerInterval(tickManager, stepTicks);
                    _ticksAdvanced += stepTicks;
                    batchTicks += stepTicks;
                }
                else
                {
                    if (_seedHash.HasValue)
                    {
                        Rand.PushState(unchecked(_seedHash.Value + _ticksAdvanced));
                        try
                        {
                            tickManager.DoSingleTick();
                        }
                        finally
                        {
                            Rand.PopState();
                        }
                    }
                    else
                    {
                        tickManager.DoSingleTick();
                    }

                    _ticksAdvanced++;
                    batchTicks++;
                    ObserveFiredIncidents();
                }

                if (sliceWatch.Elapsed.TotalMilliseconds >= _sliceMs)
                    break;
            }

            RecordBatchTps(batchTicks, sliceWatch.Elapsed.TotalSeconds);

            if (_ticksAdvanced >= _ticksRequested)
            {
                result = BuildResult(timedOut: false);
                return true;
            }

            result = null;
            return false;
        }

        private void StepStorytellerInterval(TickManager tickManager, int stepTicks)
        {
            AdvanceTicksFast(tickManager, stepTicks);

            if (stepTicks < StorytellerIntervalTicks)
                return;

            var storyteller = Find.Storyteller;
            var target = (IIncidentTarget?)Find.CurrentMap ?? Find.World;
            if (storyteller is null || target is null)
                return;

            var intervalSeed = _seedHash.HasValue
                ? unchecked(_seedHash.Value + _intervalIndex)
                : Rand.Int;
            _intervalIndex++;

            Rand.PushState(intervalSeed);
            try
            {
                foreach (var comp in storyteller.storytellerComps)
                {
                    foreach (var firing in comp.MakeIntervalIncidents(target))
                    {
                        if (firing?.def?.Worker is not { } worker)
                            continue;

                        if (!worker.CanFireNow(firing.parms))
                            continue;

                        var defName = firing.def.defName;
                        _incidentCounts[defName] = _incidentCounts.GetValueOrDefault(defName) + 1;

                        if (_executeIncidents)
                        {
                            if (worker.TryExecute(firing.parms))
                                target.StoryState?.Notify_IncidentFired(firing);
                        }
                    }
                }
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void AdvanceTicksFast(TickManager tickManager, int stepTicks)
        {
            var targetTicks = tickManager.TicksGame + stepTicks;
            if (TicksGameIntField is not null)
            {
                TicksGameIntField.SetValue(tickManager, targetTicks);
                return;
            }

            tickManager.DebugSetTicksGame(targetTicks);
        }

        private void SnapshotLastFireTicks()
        {
            SnapshotStoryState(Find.CurrentMap?.StoryState);
            if (Find.World?.StoryState is { } worldState && worldState != Find.CurrentMap?.StoryState)
                SnapshotStoryState(worldState);
        }

        private void ObserveFiredIncidents()
        {
            ObserveStoryState(Find.CurrentMap?.StoryState);
            if (Find.World?.StoryState is { } worldState && worldState != Find.CurrentMap?.StoryState)
                ObserveStoryState(worldState);
        }

        private void SnapshotStoryState(StoryState? storyState)
        {
            var dict = GetLastFireTicksDictionary(storyState);
            if (dict is null)
                return;

            foreach (var kvp in dict)
                _lastFireTicksSnapshot[kvp.Key] = kvp.Value;
        }

        private void ObserveStoryState(StoryState? storyState)
        {
            var dict = GetLastFireTicksDictionary(storyState);
            if (dict is null)
                return;

            foreach (var kvp in dict)
            {
                if (!_lastFireTicksSnapshot.TryGetValue(kvp.Key, out var prevTick) || kvp.Value > prevTick)
                {
                    var defName = kvp.Key.defName;
                    _incidentCounts[defName] = _incidentCounts.GetValueOrDefault(defName) + 1;
                    _lastFireTicksSnapshot[kvp.Key] = kvp.Value;
                }
            }
        }

        private static Dictionary<IncidentDef, int>? GetLastFireTicksDictionary(StoryState? storyState)
        {
            if (storyState is null || LastFireTicksField is null)
                return null;

            return LastFireTicksField.GetValue(storyState) as Dictionary<IncidentDef, int>;
        }

        private void RecordBatchTps(int batchTicks, double batchSeconds)
        {
            if (batchTicks <= 0 || batchSeconds <= 0)
                return;

            var tps = batchTicks / batchSeconds;
            if (tps < _minTps)
                _minTps = tps;
        }

        private object BuildResult(bool timedOut)
        {
            var wallSeconds = Math.Max(_totalWallWatch.Elapsed.TotalSeconds, 0.0001);
            var meanTps = _ticksAdvanced / wallSeconds;
            var minTps = _minTps == double.MaxValue ? meanTps : _minTps;
            var totalIncidents = 0;
            foreach (var count in _incidentCounts.Values)
                totalIncidents += count;

            var daysAdvanced = (double)_ticksAdvanced / GenDate.TicksPerDay;
            var mode = _storytellerOnly ? "storyteller_only" : "full";
            var ticksGame = Find.TickManager?.TicksGame ?? 0;

            return new
            {
                ok = true,
                mode,
                seed = _seed,
                ticks_requested = _ticksRequested,
                ticks_advanced = _ticksAdvanced,
                days_advanced = Math.Round(daysAdvanced, 4),
                ticks_game = ticksGame,
                wall_seconds = Math.Round(wallSeconds, 4),
                mean_tps = Math.Round(meanTps, 2),
                min_tps = Math.Round(minTps, 2),
                timed_out = timedOut,
                incident_counts = _incidentCounts,
                total_incidents = totalIncidents,
                summary = $"Advanced {_ticksAdvanced} ticks ({daysAdvanced:F2} days) in {wallSeconds:F2}s ({mode}, mean {meanTps:F0} TPS, {totalIncidents} incidents{(timedOut ? ", TIMED OUT" : "")}).",
            };
        }
    }
}
