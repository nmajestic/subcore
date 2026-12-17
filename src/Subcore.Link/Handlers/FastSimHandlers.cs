using System.Diagnostics;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace Subcore.Link.Handlers;

internal sealed class FastSimCommandModule : ILinkCommandModule
{
    public void Register(LinkCommandRegistry registry)
    {
        registry.Register(LinkMethods.SimSetup, HandleSimSetup, requiresPlaying: true);
        registry.RegisterMultiTick(LinkMethods.SimAdvance, ctx => new SimAdvanceOperation(ctx), requiresPlaying: true);
    }

    private static SimSetupResponse HandleSimSetup(LinkCommandContext ctx)
    {
        var req = FastSimContracts.ParseSetup(ctx.Params);
        var seed = !string.IsNullOrWhiteSpace(req.Seed)
            ? req.Seed
            : (!string.IsNullOrWhiteSpace(Find.World?.info?.seedString)
                ? Find.World.info.seedString
                : "subcore");

        var seedHash = GenText.StableStringHash(seed);

        if (Find.World?.info is { } worldInfo)
            worldInfo.seedString = seed;

        if (!string.IsNullOrWhiteSpace(req.Storyteller))
        {
            var storytellerDef = DefDatabase<StorytellerDef>.GetNamedSilentFail(req.Storyteller);
            if (storytellerDef is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown StorytellerDef '{req.Storyteller}'.");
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
                        $"Failed to apply StorytellerDef '{req.Storyteller}': {ex.Message}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(req.Difficulty))
        {
            var difficultyDef = DefDatabase<DifficultyDef>.GetNamedSilentFail(req.Difficulty);
            if (difficultyDef is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown DifficultyDef '{req.Difficulty}'.");
            }

            if (Find.Storyteller is not null)
            {
                Find.Storyteller.difficultyDef = difficultyDef;
                Find.Storyteller.difficulty = new Difficulty(difficultyDef);
            }
        }

        if (req.ClearWeather && Find.CurrentMap?.weatherManager is { } weatherManager && WeatherDefOf.Clear is not null)
        {
            weatherManager.TransitionTo(WeatherDefOf.Clear);
        }

        if (req.MuteAudio)
        {
            Prefs.VolumeMaster = 0f;
            AudioListener.volume = 0f;
        }

        var activeStoryteller = Find.Storyteller?.def?.defName;
        var activeDifficulty = Find.Storyteller?.difficultyDef?.defName;
        var ticksGame = Find.TickManager?.TicksGame ?? 0;
        var mapSize = Find.CurrentMap is { } map
            ? new LinkGridPoint(map.Size.x, map.Size.z)
            : null;

        return FastSimContracts.BuildSetupResponse(
            seed,
            seedHash,
            activeStoryteller,
            activeDifficulty,
            ticksGame,
            mapSize,
            req.ClearWeather,
            req.MuteAudio);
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

            var req = FastSimContracts.ParseAdvance(ctx.Params);
            _ticksRequested = req.TicksRequested;
            _storytellerOnly = req.StorytellerOnly;
            _executeIncidents = req.ExecuteIncidents;
            _sliceMs = req.SliceMs;
            _maxWallSeconds = req.MaxWallSeconds;

            if (req.Seed is not null)
            {
                _seed = req.Seed;
                _seedHash = GenText.StableStringHash(req.Seed);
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

        private SimAdvanceResponse BuildResult(bool timedOut) =>
            FastSimContracts.BuildAdvanceResponse(
                storytellerOnly: _storytellerOnly,
                seed: _seed,
                ticksRequested: _ticksRequested,
                ticksAdvanced: _ticksAdvanced,
                ticksGame: Find.TickManager?.TicksGame ?? 0,
                rawWallSeconds: _totalWallWatch.Elapsed.TotalSeconds,
                observedMinTps: _minTps == double.MaxValue ? null : _minTps,
                timedOut: timedOut,
                incidentCounts: _incidentCounts);
    }
}
