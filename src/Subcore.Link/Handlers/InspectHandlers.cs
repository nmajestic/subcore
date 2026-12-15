using System.Diagnostics;
using System.Globalization;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>
/// Auto-discovered Subcore Link command module providing bounded live C# object graph inspection
/// (<c>state.inspect</c>), safe read-only expression evaluation (<c>state.eval</c>), and
/// temporary auto-unpatching Harmony tracepoints (<c>state.trace</c>).
/// </summary>
internal sealed class InspectCommandModule : ILinkCommandModule
{
    private static readonly LiveInspectRootResolver RimWorldRoots = new()
    {
        ResolveGame = ResolveGame,
        ResolveMap = ResolveActiveMap,
        ResolveWorld = ResolveWorld,
        ResolvePawn = ResolvePawn,
        ResolveThing = ResolveThing,
        ResolveDef = ResolveDef,
        ResolveComponent = ResolveRimWorldComponent,
    };

    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(LinkMethods.StateInspect, HandleInspect, requiresPlaying: false);
        registry.Register(LinkMethods.StateEval, HandleEval, requiresPlaying: false);
        registry.RegisterMultiTick(LinkMethods.StateTrace, ctx => new TraceMultiTickOperation(ctx), requiresPlaying: false);
    }

    private static object HandleInspect(LinkCommandContext ctx)
    {
        var path = ctx.GetString("path");
        if (string.IsNullOrWhiteSpace(path))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'path' is required.");

        var maxDepth = ctx.GetInt("max_depth", LiveObjectInspector.DefaultMaxDepth);
        var maxItems = ctx.GetInt("max_items", LiveObjectInspector.DefaultMaxItems);
        var maxBytes = ctx.GetInt("max_bytes", LiveObjectInspector.DefaultMaxBytes);

        var options = new InspectOptions(maxDepth, maxItems, maxBytes);
        return LiveObjectInspector.Inspect(path, RimWorldRoots, options);
    }

    private static object HandleEval(LinkCommandContext ctx)
    {
        var expr = ctx.GetString("expr");
        if (string.IsNullOrWhiteSpace(expr))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'expr' is required.");

        var maxDepth = ctx.GetInt("max_depth", LiveObjectInspector.DefaultMaxDepth);
        var maxItems = ctx.GetInt("max_items", LiveObjectInspector.DefaultMaxItems);
        var maxBytes = ctx.GetInt("max_bytes", LiveObjectInspector.DefaultMaxBytes);
        var timeoutMs = ctx.GetInt("timeout_ms", LiveExpressionEvaluator.DefaultTimeoutMs);

        var options = new EvalOptions(maxDepth, maxItems, maxBytes, timeoutMs);
        return LiveExpressionEvaluator.Evaluate(expr, RimWorldRoots, options);
    }

    private sealed class TraceMultiTickOperation : ILinkMultiTickOperation, IDisposable
    {
        private readonly LinkCommandContext _ctx;
        private readonly HarmonyTraceSession _session;

        public TraceMultiTickOperation(LinkCommandContext ctx)
        {
            _ctx = ctx;

            var target = ctx.GetString("target");
            if (string.IsNullOrWhiteSpace(target))
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'target' is required.");

            var limit = ctx.GetInt("limit", LiveTraceEngine.DefaultLimit);
            var timeoutMs = ctx.GetInt("timeout_ms", LiveTraceEngine.DefaultTimeoutMs);
            var maxBytes = ctx.GetInt("max_bytes", LiveObjectInspector.DefaultMaxBytes);

            var options = new TraceOptions(limit, timeoutMs, maxBytes);
            _session = LiveTraceEngine.StartTrace(target, options);
        }

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            if (_ctx.CancellationToken.IsCancellationRequested)
            {
                _session.StopAndUnpatch();
                _ctx.CancellationToken.ThrowIfCancellationRequested();
            }

            if (_session.IsComplete)
            {
                result = _session.CompleteAndBuildResult();
                return true;
            }

            result = null;
            return false;
        }

        public void Dispose() => _session.Dispose();
    }

    private static object? ResolveGame() =>
        Current.ProgramState == ProgramState.Playing ? Current.Game : null;

    private static object? ResolveActiveMap() =>
        Current.ProgramState == ProgramState.Playing
            ? (Find.CurrentMap ?? Find.AnyPlayerHomeMap)
            : null;

    private static object? ResolveWorld() =>
        Current.ProgramState == ProgramState.Playing ? Find.World : null;

    private static object? ResolvePawn(string idOrName)
    {
        if (Current.ProgramState != ProgramState.Playing)
        {
            throw new LinkCommandException(
                LinkErrorCodes.NotPlaying,
                $"Cannot resolve 'pawn:{idOrName}' while not playing (current ProgramState: {Current.ProgramState}).");
        }

        var activeMap = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
        var hasId = int.TryParse(idOrName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idNum);

        foreach (var pawn in EnumerateAllPawns(activeMap))
        {
            if (hasId && pawn.thingIDNumber == idNum)
                return pawn;

            var shortName = pawn.NameShortColored.RawText?.StripTags() ?? pawn.LabelShort;
            if (string.Equals(shortName, idOrName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pawn.LabelShort, idOrName, StringComparison.OrdinalIgnoreCase))
            {
                return pawn;
            }
        }

        return null;
    }

    private static object? ResolveThing(int thingId)
    {
        if (Current.ProgramState != ProgramState.Playing)
        {
            throw new LinkCommandException(
                LinkErrorCodes.NotPlaying,
                $"Cannot resolve 'thing:{thingId}' while not playing (current ProgramState: {Current.ProgramState}).");
        }

        var activeMap = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
        if (activeMap?.listerThings?.AllThings is { } activeThings)
        {
            foreach (var thing in activeThings)
            {
                if (thing.thingIDNumber == thingId)
                    return thing;
            }
        }

        if (Find.Maps is { } maps)
        {
            foreach (var map in maps)
            {
                if (map == activeMap || map.listerThings?.AllThings is not { } things)
                    continue;

                foreach (var thing in things)
                {
                    if (thing.thingIDNumber == thingId)
                        return thing;
                }
            }
        }

        return null;
    }

    private static object? ResolveDef(string defName, string? defTypeName)
    {
        if (!string.IsNullOrWhiteSpace(defTypeName))
        {
            var resolvedType = GenDefDatabase.AllDefTypesWithDatabases()
                .FirstOrDefault(t => string.Equals(t.Name, defTypeName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.FullName, defTypeName, StringComparison.OrdinalIgnoreCase));

            return resolvedType is null
                ? null
                : GenDefDatabase.GetDef(resolvedType, defName, errorOnFail: false);
        }

        foreach (var type in GenDefDatabase.AllDefTypesWithDatabases())
        {
            var candidate = GenDefDatabase.GetDef(type, defName, errorOnFail: false);
            if (candidate is not null)
                return candidate;
        }

        return null;
    }

    private static object? ResolveRimWorldComponent(object target, string typeName)
    {
        IEnumerable<object>? components = target switch
        {
            Game game => game.components,
            Map map => map.components,
            ThingWithComps twc => twc.AllComps,
            HediffWithComps hwc => hwc.comps,
            _ => null,
        };

        if (components is null)
            return null;

        foreach (var comp in components)
        {
            if (comp is null)
                continue;

            var t = comp.GetType();
            if (string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(t.FullName, typeName, StringComparison.OrdinalIgnoreCase)
                || (t.FullName is not null && t.FullName.EndsWith("." + typeName, StringComparison.OrdinalIgnoreCase)))
            {
                return comp;
            }
        }

        return null;
    }

    private static IEnumerable<Pawn> EnumerateAllPawns(Map? activeMap)
    {
        if (activeMap?.mapPawns?.AllPawns is { } activePawns)
        {
            foreach (var pawn in activePawns)
                yield return pawn;
        }

        if (Find.Maps is { } maps)
        {
            foreach (var map in maps)
            {
                if (map == activeMap || map.mapPawns?.AllPawns is not { } mapPawns)
                    continue;

                foreach (var pawn in mapPawns)
                    yield return pawn;
            }
        }
    }
}
