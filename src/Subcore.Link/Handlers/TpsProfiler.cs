using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Verse;

namespace Subcore.Link.Handlers;

internal sealed class TpsProfiler : ILinkMultiTickOperation, IDisposable
{
    private static readonly FieldInfo? TickListNormalField =
        typeof(TickManager).GetField("tickListNormal", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly FieldInfo? TickListRareField =
        typeof(TickManager).GetField("tickListRare", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly FieldInfo? TickListLongField =
        typeof(TickManager).GetField("tickListLong", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly FieldInfo? TickListListsField =
        typeof(TickList).GetField("thingLists", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private readonly int _sampleMs;
    private readonly int _sampleTicks;
    private readonly int _topN;
    private readonly MethodProfiler? _methodProfiler;
    private readonly long _startTimestamp;
    private readonly int _startTicksGame;

    private long _lastTimestamp;
    private int _lastTicksGame;
    private double _lastInstantTps;
    private double _minTps = double.MaxValue;
    private bool _hasTpsSample;

    private TpsProfiler(int sampleMs, int sampleTicks, bool profileMethods, int topN)
    {
        _sampleMs = sampleMs;
        _sampleTicks = sampleTicks;
        _topN = topN;
        _methodProfiler = profileMethods ? MethodProfiler.Start() : null;
        _startTimestamp = Stopwatch.GetTimestamp();
        _startTicksGame = Find.TickManager?.TicksGame ?? 0;
        _lastTimestamp = _startTimestamp;
        _lastTicksGame = _startTicksGame;
    }

    public static TpsProfiler CreateOperation(LinkCommandContext context)
    {
        var req = PerfContracts.ParseRequest(context.Params);
        return new TpsProfiler(req.SampleMs, req.SampleTicks, req.ProfileMethods, req.Top);
    }

    public void Dispose() => _methodProfiler?.Dispose();

    public bool Step(Stopwatch frameBudget, out object? result)
    {
        var tickManager = Find.TickManager;
        if (tickManager is null)
        {
            result = BuildSnapshot(tickManager: null, elapsedMs: 0, ticksSampled: 0);
            return true;
        }

        var now = Stopwatch.GetTimestamp();
        var currentTicksGame = tickManager.TicksGame;
        var intervalTicks = currentTicksGame - _lastTicksGame;
        var intervalSec = Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds;

        if (intervalTicks > 0 && intervalSec > 0)
        {
            var instantTps = intervalTicks / intervalSec;
            _lastInstantTps = instantTps;
            if (instantTps < _minTps)
                _minTps = instantTps;
            _hasTpsSample = true;
        }

        _lastTimestamp = now;
        _lastTicksGame = currentTicksGame;

        var totalElapsedMs = Stopwatch.GetElapsedTime(_startTimestamp, now).TotalMilliseconds;
        var ticksSampled = currentTicksGame - _startTicksGame;

        var doneInstant = _sampleMs == 0 && _sampleTicks <= 0;
        var doneByTime = _sampleMs > 0 && totalElapsedMs >= _sampleMs;
        var doneByTicks = _sampleTicks > 0 && ticksSampled >= _sampleTicks;

        if (doneInstant || doneByTime || doneByTicks)
        {
            result = BuildSnapshot(tickManager, totalElapsedMs, ticksSampled);
            return true;
        }

        result = null;
        return false;
    }

    private StatePerfResponse BuildSnapshot(TickManager? tickManager, double elapsedMs, int ticksSampled)
    {
        var methodProfile = _methodProfiler?.StopAndBuildReport(ticksSampled, elapsedMs, _topN);

        var paused = tickManager?.Paused ?? true;
        var timeSpeed = tickManager?.CurTimeSpeed.ToString() ?? "Paused";
        var tickRateMultiplier = tickManager?.TickRateMultiplier ?? 0f;

        var map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
        var componentProbeStart = Stopwatch.GetTimestamp();
        var mapComponents = CollectComponents(map?.components);
        var gameComponents = CollectComponents(Current.Game?.components);
        var componentProbeMs = Math.Round(Stopwatch.GetElapsedTime(componentProbeStart).TotalMilliseconds, 4);

        var tickLists = new PerfTickListsInfo(
            Normal: CountTickListEntities(tickManager, TickListNormalField),
            Rare: CountTickListEntities(tickManager, TickListRareField),
            Long: CountTickListEntities(tickManager, TickListLongField),
            MapThings: map?.listerThings?.AllThings?.Count ?? 0,
            MapPawns: map?.mapPawns?.AllPawnsCount ?? 0);

        var memory = new PerfMemoryInfo(
            ManagedMb: Math.Round(GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0), 2),
            WorkingSetMb: Math.Round(Environment.WorkingSet / (1024.0 * 1024.0), 2),
            GcGen0: GC.CollectionCount(0),
            GcGen1: GC.CollectionCount(1),
            GcGen2: GC.CollectionCount(2));

        return PerfContracts.BuildResponse(
            ticksSampled: ticksSampled,
            elapsedMs: elapsedMs,
            ticksGame: tickManager?.TicksGame ?? 0,
            paused: paused,
            timeSpeed: timeSpeed,
            tickRateMultiplier: tickRateMultiplier,
            hasTpsSample: _hasTpsSample,
            lastInstantTps: _lastInstantTps,
            minObservedTps: _minTps,
            tickLists: tickLists,
            components: new PerfComponentsInfo(componentProbeMs, mapComponents, gameComponents),
            memory: memory,
            methodProfile: methodProfile);
    }

    private static int? CountTickListEntities(TickManager? tickManager, FieldInfo? tickListField)
    {
        if (tickManager is null || tickListField is null || TickListListsField is null)
            return null;

        if (tickListField.GetValue(tickManager) is not TickList tickList)
            return null;

        if (TickListListsField.GetValue(tickList) is not IList buckets)
            return null;

        var total = 0;
        foreach (var bucket in buckets)
        {
            if (bucket is ICollection collection)
                total += collection.Count;
        }

        return total;
    }

    private static CappedListResult<PerfComponentEntry> CollectComponents<T>(IReadOnlyList<T>? components)
        where T : class
    {
        if (components is null)
            return new CappedListResult<PerfComponentEntry>(Total: 0, LeftOut: 0, Items: []);

        var total = components.Count;
        var take = Math.Min(total, PerfContracts.ComponentCap);
        var items = new PerfComponentEntry[take];

        for (var i = 0; i < take; i++)
        {
            var type = components[i].GetType();
            items[i] = new PerfComponentEntry(
                Type: type.FullName ?? type.Name,
                Assembly: type.Assembly.GetName().Name);
        }

        return new CappedListResult<PerfComponentEntry>(
            Total: total,
            LeftOut: Math.Max(0, total - take),
            Items: items);
    }
}
