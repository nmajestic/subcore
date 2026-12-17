using System.Diagnostics;
using System.Globalization;
using Verse;

namespace Subcore.Link.Handlers;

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
        var req = InspectContracts.ParseInspect(ctx.Params);
        return LiveObjectInspector.Inspect(req.Path, RimWorldRoots, req.Options);
    }

    private static object HandleEval(LinkCommandContext ctx)
    {
        var req = InspectContracts.ParseEval(ctx.Params);
        return LiveExpressionEvaluator.Evaluate(req.Expr, RimWorldRoots, req.Options);
    }

    private sealed class TraceMultiTickOperation : ILinkMultiTickOperation, IDisposable
    {
        private readonly LinkCommandContext _ctx;
        private readonly HarmonyTraceSession _session;

        public TraceMultiTickOperation(LinkCommandContext ctx)
        {
            _ctx = ctx;
            var req = InspectContracts.ParseTrace(ctx.Params);
            _session = LiveTraceEngine.StartTrace(req.Target, req.Options);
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
