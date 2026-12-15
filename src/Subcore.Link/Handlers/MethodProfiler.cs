using System.Reflection;
using RimWorld.Planet;
using Subcore.Core.Link;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>
/// On-demand, zero-idle-overhead live mod tick and Harmony patch profiler.
/// Dynamically wraps active mod tick methods and Harmony patches only during an active
/// <c>state.perf</c> sampling window with <c>profile_methods=true</c>, unpatching cleanly on stop/dispose.
/// </summary>
internal sealed class MethodProfiler : IDisposable
{
    private const int MaxInstrumentedMethods = 250;

    private readonly MethodProfileAggregator _aggregator;
    private readonly ReflectionHarmonyMethodPatcher? _patcher;
    private readonly long _startWindowAllocatedBytes;
    private readonly string _mode;
    private readonly int _instrumentedCount;
    private readonly string? _note;
    private int _disposed;

    private MethodProfiler(
        MethodProfileAggregator aggregator,
        ReflectionHarmonyMethodPatcher? patcher,
        long startWindowAllocatedBytes,
        string mode,
        int instrumentedCount,
        string? note)
    {
        _aggregator = aggregator;
        _patcher = patcher;
        _startWindowAllocatedBytes = startWindowAllocatedBytes;
        _mode = mode;
        _instrumentedCount = instrumentedCount;
        _note = note;
    }

    public static MethodProfiler Start()
    {
        var aggregator = new MethodProfileAggregator();
        var assemblyNameToMod = BuildAssemblyNameToModMap();
        var linkAssembly = typeof(MethodProfiler).Assembly;

        var targets = new List<(MethodBase Method, string Symbol, string Mod)>();
        var seenMethods = new HashSet<MethodBase>();

        DiscoverActiveComponentTickMethods(assemblyNameToMod, linkAssembly, targets, seenMethods);
        var componentTargetCount = targets.Count;

        var harmonyType = ReflectionHarmonyMethodPatcher.FindHarmonyType();
        if (harmonyType is null)
        {
            foreach (var (_, symbol, mod) in targets)
                aggregator.RegisterMethod(symbol, mod);

            return new MethodProfiler(
                aggregator,
                patcher: null,
                startWindowAllocatedBytes: GC.GetAllocatedBytesForCurrentThread(),
                mode: "components_only",
                instrumentedCount: 0,
                note: componentTargetCount > 0
                    ? $"Harmony is not loaded; {componentTargetCount} active mod component tick method(s) detected, degraded to window-only timing."
                    : "Harmony is not loaded; degraded to window-only timing.");
        }

        var harmonyPatchCount = 0;
        var activeHarmonyPatches = ReflectionHarmonyMethodPatcher.DiscoverActiveHarmonyPatchMethods(
            harmonyType,
            ReflectionHarmonyMethodPatcher.DefaultHarmonyId);

        foreach (var (patchMethod, owner) in activeHarmonyPatches)
        {
            if (patchMethod.DeclaringType?.Assembly == linkAssembly)
                continue;

            var asmName = patchMethod.DeclaringType?.Assembly.GetName().Name;
            if (MethodAttributionResolver.IsFrameworkAssemblyName(asmName))
                continue;

            if (!seenMethods.Add(patchMethod))
                continue;

            var mod = MethodAttributionResolver.ResolveMod(asmName, assemblyNameToMod, owner);
            var symbol = MethodAttributionResolver.FormatSymbol(patchMethod);
            targets.Add((patchMethod, symbol, mod));
            harmonyPatchCount++;
        }

        ReflectionHarmonyMethodPatcher patcher;
        try
        {
            patcher = ReflectionHarmonyMethodPatcher.Start(
                aggregator,
                targets,
                ReflectionHarmonyMethodPatcher.DefaultHarmonyId,
                MaxInstrumentedMethods);
        }
        catch (InvalidOperationException ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InvalidRequest, ex.Message);
        }

        var mode = harmonyPatchCount > 0 ? "harmony_and_components" : "components_only";
        var note = patcher.HarmonyAvailable
            ? null
            : "Harmony runtime Patch API is unavailable; degraded to window-only timing.";

        return new MethodProfiler(
            aggregator,
            patcher,
            startWindowAllocatedBytes: GC.GetAllocatedBytesForCurrentThread(),
            mode: mode,
            instrumentedCount: patcher.PatchedCount,
            note: note);
    }

    public MethodProfileResult StopAndBuildReport(int ticksSampled, double elapsedMs, int topN)
    {
        var windowAllocatedBytes = Math.Max(0L, GC.GetAllocatedBytesForCurrentThread() - _startWindowAllocatedBytes);
        try
        {
            return _aggregator.BuildReport(
                ticksSampled: ticksSampled,
                sampledElapsedMs: elapsedMs,
                windowAllocatedBytes: windowAllocatedBytes,
                topN: topN,
                mode: _mode,
                instrumentedCount: _instrumentedCount,
                note: _note);
        }
        finally
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _patcher?.Dispose();
    }

    private static Dictionary<string, string> BuildAssemblyNameToModMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var runningMods = LoadedModManager.RunningModsListForReading;
        if (runningMods is null)
            return map;

        foreach (var mod in runningMods)
        {
            if (mod is null || string.IsNullOrWhiteSpace(mod.PackageId))
                continue;

            var loadedAssemblies = mod.assemblies?.loadedAssemblies;
            if (loadedAssemblies is null)
                continue;

            foreach (var asm in loadedAssemblies)
            {
                var asmName = asm?.GetName().Name;
                if (!string.IsNullOrWhiteSpace(asmName) && !map.ContainsKey(asmName))
                    map[asmName] = mod.PackageId;
            }
        }

        return map;
    }

    private static void DiscoverActiveComponentTickMethods(
        Dictionary<string, string> assemblyNameToMod,
        Assembly linkAssembly,
        List<(MethodBase Method, string Symbol, string Mod)> targets,
        HashSet<MethodBase> seenMethods)
    {
        var seenTypes = new HashSet<Type>();

        if (Find.Maps is { } maps)
        {
            foreach (var map in maps)
            {
                if (map is null)
                    continue;

                if (map.components is { } mapComponents)
                {
                    foreach (var comp in mapComponents)
                    {
                        if (comp is null)
                            continue;

                        TryAddTickOverride(
                            comp.GetType(),
                            typeof(MapComponent),
                            nameof(MapComponent.MapComponentTick),
                            assemblyNameToMod,
                            linkAssembly,
                            seenTypes,
                            seenMethods,
                            targets);
                    }
                }

                DiscoverActiveThingCompTickMethods(
                    map,
                    assemblyNameToMod,
                    linkAssembly,
                    seenTypes,
                    seenMethods,
                    targets);
            }
        }

        if (Current.Game?.components is { } gameComponents)
        {
            foreach (var comp in gameComponents)
            {
                if (comp is null)
                    continue;

                TryAddTickOverride(
                    comp.GetType(),
                    typeof(GameComponent),
                    nameof(GameComponent.GameComponentTick),
                    assemblyNameToMod,
                    linkAssembly,
                    seenTypes,
                    seenMethods,
                    targets);
            }
        }

        if (Find.World?.components is { } worldComponents)
        {
            foreach (var comp in worldComponents)
            {
                if (comp is null)
                    continue;

                TryAddTickOverride(
                    comp.GetType(),
                    typeof(WorldComponent),
                    nameof(WorldComponent.WorldComponentTick),
                    assemblyNameToMod,
                    linkAssembly,
                    seenTypes,
                    seenMethods,
                    targets);
            }
        }
    }

    private static void DiscoverActiveThingCompTickMethods(
        Map map,
        Dictionary<string, string> assemblyNameToMod,
        Assembly linkAssembly,
        HashSet<Type> seenTypes,
        HashSet<MethodBase> seenMethods,
        List<(MethodBase Method, string Symbol, string Mod)> targets)
    {
        var allThings = map.listerThings?.AllThings;
        if (allThings is null)
            return;

        var seenDefs = new HashSet<ThingDef>();
        for (var i = 0; i < allThings.Count; i++)
        {
            if (allThings[i] is not ThingWithComps twc)
                continue;

            if (twc.def is not null && !seenDefs.Add(twc.def))
                continue;

            var comps = twc.AllComps;
            if (comps is null)
                continue;

            for (var j = 0; j < comps.Count; j++)
            {
                var comp = comps[j];
                if (comp is null)
                    continue;

                var compType = comp.GetType();
                if (!seenTypes.Add(compType))
                    continue;

                TryAddMethodOnType(
                    compType,
                    typeof(ThingComp),
                    nameof(ThingComp.CompTick),
                    assemblyNameToMod,
                    linkAssembly,
                    seenMethods,
                    targets);
                TryAddMethodOnType(
                    compType,
                    typeof(ThingComp),
                    nameof(ThingComp.CompTickRare),
                    assemblyNameToMod,
                    linkAssembly,
                    seenMethods,
                    targets);
            }
        }
    }

    private static void TryAddTickOverride(
        Type concreteType,
        Type baseType,
        string methodName,
        Dictionary<string, string> assemblyNameToMod,
        Assembly linkAssembly,
        HashSet<Type> seenTypes,
        HashSet<MethodBase> seenMethods,
        List<(MethodBase Method, string Symbol, string Mod)> targets)
    {
        if (!seenTypes.Add(concreteType))
            return;

        TryAddMethodOnType(concreteType, baseType, methodName, assemblyNameToMod, linkAssembly, seenMethods, targets);
    }

    private static void TryAddMethodOnType(
        Type concreteType,
        Type baseType,
        string methodName,
        Dictionary<string, string> assemblyNameToMod,
        Assembly linkAssembly,
        HashSet<MethodBase> seenMethods,
        List<(MethodBase Method, string Symbol, string Mod)> targets)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var method = concreteType.GetMethod(methodName, flags, binder: null, types: Type.EmptyTypes, modifiers: null);
        if (method is null || method.DeclaringType == baseType || method.DeclaringType is null)
            return;

        var declaringAsm = method.DeclaringType.Assembly;
        if (declaringAsm == linkAssembly)
            return;

        var asmName = declaringAsm.GetName().Name;
        if (!MethodAttributionResolver.IsModAssemblyName(asmName, assemblyNameToMod))
            return;

        if (!seenMethods.Add(method))
            return;

        var mod = MethodAttributionResolver.ResolveMod(asmName, assemblyNameToMod);
        var symbol = MethodAttributionResolver.FormatSymbol(method);
        targets.Add((method, symbol, mod));
    }
}
