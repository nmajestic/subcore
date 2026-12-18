using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Subcore.Link;

namespace Subcore.Core.Link;

public sealed record MethodProfileEntry(
    string Symbol,
    string Mod,
    long Calls,
    double MeanMs,
    double P99Ms,
    double TotalMs,
    double BytesPerTick);

public sealed record MethodProfileResult(
    bool Enabled,
    string Mode,
    int InstrumentedCount,
    int TotalTrackedMethods,
    int TicksSampled,
    double SampledElapsedMs,
    double AttributedTotalMs,
    double UnattributedMs,
    double UnattributedPct,
    double UnattributedBytesPerTick,
    string UnattributedSummary,
    IReadOnlyList<MethodProfileEntry> TopMethods,
    string? Note = null,
    double? MaxMeanMs = null,
    double? MaxBytesPerTick = null);

public static class MethodAttributionResolver
{
    public const string VanillaModId = "ludeon.rimworld";

    private static readonly string[] VanillaAssemblyPrefixes =
    [
        "Assembly-CSharp",
        "UnityEngine",
        "Unity.",
        "UnityStubs",
        "Waylith",
        "RimWorldWaylith",
    ];

    private static readonly string[] FrameworkAssemblyPrefixes =
    [
        "System",
        "mscorlib",
        "netstandard",
        "Microsoft.",
        "Mono.",
        "MonoMod",
        "0Harmony",
        "HarmonyLib",
        "Subcore.Link",
        "Brutal",
    ];

    public static string ResolveMod(
        string? assemblyName,
        IReadOnlyDictionary<string, string>? assemblyToMod,
        string? harmonyOwner = null)
    {
        if (!string.IsNullOrWhiteSpace(assemblyName)
            && assemblyToMod is not null
            && assemblyToMod.TryGetValue(assemblyName, out var packageId)
            && !string.IsNullOrWhiteSpace(packageId))
        {
            return packageId;
        }

        if (!string.IsNullOrWhiteSpace(harmonyOwner))
            return harmonyOwner.Trim();

        if (!string.IsNullOrWhiteSpace(assemblyName))
        {
            if (IsVanillaAssemblyName(assemblyName))
                return VanillaModId;

            return assemblyName.Trim();
        }

        return "unknown";
    }

    public static bool IsModAssemblyName(
        string? assemblyName,
        IReadOnlyDictionary<string, string>? assemblyToMod)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
            return false;

        if (IsFrameworkAssemblyName(assemblyName))
            return false;

        if (assemblyToMod is not null && assemblyToMod.TryGetValue(assemblyName, out var pkg))
        {
            return !string.Equals(pkg, VanillaModId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(pkg, "subcore.link", StringComparison.OrdinalIgnoreCase);
        }

        return !IsVanillaAssemblyName(assemblyName);
    }

    public static bool IsVanillaAssemblyName(string? assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
            return false;

        foreach (var prefix in VanillaAssemblyPrefixes)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsFrameworkAssemblyName(string? assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
            return false;

        foreach (var prefix in FrameworkAssemblyPrefixes)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static string FormatSymbol(MethodBase method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return FormatSymbol(method.DeclaringType, method.Name);
    }

    public static string FormatSymbol(Type? declaringType, string methodName)
    {
        if (declaringType is null)
            return methodName;

        var typeName = (declaringType.FullName ?? declaringType.Name).Replace('+', '.');
        return $"{typeName}.{methodName}";
    }
}

public sealed class MethodProfileAggregator
{
    public const int DefaultTopN = 10;
    public const int MaxTopN = 25;
    public const int DefaultMaxSamplesPerMethod = 2048;

    private sealed class MethodBucket(string symbol, string mod, int maxSamples)
    {
        public string Symbol { get; } = symbol;
        public string Mod { get; } = mod;
        public long Calls;
        public long TotalStopwatchTicks;
        public long TotalAllocatedBytes;

        private readonly long[] _samples = new long[maxSamples];
        private int _sampleCount;

        public void AddSample(long elapsedStopwatchTicks, long allocatedBytes)
        {
            var ticks = elapsedStopwatchTicks > 0 ? elapsedStopwatchTicks : 0;
            var bytes = allocatedBytes > 0 ? allocatedBytes : 0;

            var callIndex = Calls;
            Calls = callIndex + 1;
            TotalStopwatchTicks += ticks;
            TotalAllocatedBytes += bytes;

            if (_sampleCount < _samples.Length)
            {
                _samples[_sampleCount] = ticks;
                _sampleCount++;
            }
            else
            {
                _samples[(int)(callIndex % _samples.Length)] = ticks;
            }
        }

        public long ComputeP99StopwatchTicks()
        {
            var count = _sampleCount;
            if (count <= 0)
                return 0;

            var copy = new long[count];
            Array.Copy(_samples, copy, count);
            Array.Sort(copy);

            var index = (int)Math.Ceiling(0.99 * count) - 1;
            if (index < 0)
                index = 0;
            else if (index >= count)
                index = count - 1;

            return copy[index];
        }
    }

    private readonly object _sync = new();
    private readonly List<MethodBucket> _buckets = [];
    private readonly Dictionary<string, int> _slotByKey = new(StringComparer.Ordinal);
    private readonly long _stopwatchFrequency;
    private readonly int _maxSamplesPerMethod;

    public MethodProfileAggregator(
        long? stopwatchFrequency = null,
        int maxSamplesPerMethod = DefaultMaxSamplesPerMethod)
    {
        _stopwatchFrequency = stopwatchFrequency is > 0 ? stopwatchFrequency.Value : Stopwatch.Frequency;
        _maxSamplesPerMethod = Math.Clamp(maxSamplesPerMethod, 16, 65536);
    }

    public int RegisteredCount
    {
        get
        {
            lock (_sync)
                return _buckets.Count;
        }
    }

    public int RegisterMethod(string symbol, string mod)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        var normalizedMod = string.IsNullOrWhiteSpace(mod) ? "unknown" : mod.Trim();
        var key = $"{normalizedMod}|{symbol}";

        lock (_sync)
        {
            if (_slotByKey.TryGetValue(key, out var existingSlot))
                return existingSlot;

            var slot = _buckets.Count;
            _buckets.Add(new MethodBucket(symbol, normalizedMod, _maxSamplesPerMethod));
            _slotByKey[key] = slot;
            return slot;
        }
    }

    public void RecordSample(int slot, long elapsedStopwatchTicks, long allocatedBytes)
    {
        lock (_sync)
        {
            if ((uint)slot >= (uint)_buckets.Count)
                return;

            _buckets[slot].AddSample(elapsedStopwatchTicks, allocatedBytes);
        }
    }

    public void RecordSample(string symbol, string mod, double elapsedMs, long allocatedBytes)
    {
        var slot = RegisterMethod(symbol, mod);
        var ticks = (long)Math.Round(Math.Max(0.0, elapsedMs) * _stopwatchFrequency / 1000.0);
        RecordSample(slot, ticks, allocatedBytes);
    }

    public MethodProfileResult BuildReport(
        int ticksSampled,
        double sampledElapsedMs,
        long windowAllocatedBytes = 0,
        int topN = DefaultTopN,
        string mode = "harmony_and_components",
        int? instrumentedCount = null,
        string? note = null)
    {
        var clampedTop = ClampTopN(topN);
        var safeTicks = Math.Max(0, ticksSampled);
        var safeElapsedMs = Math.Max(0.0, sampledElapsedMs);
        var safeWindowBytes = Math.Max(0L, windowAllocatedBytes);
        var tickMsFactor = 1000.0 / _stopwatchFrequency;

        var entries = new List<MethodProfileEntry>();
        var attributedTotalMs = 0.0;
        var attributedTotalBytes = 0L;
        var maxMeanMs = 0.0;
        var maxBytesPerTick = 0.0;
        int registered;

        lock (_sync)
        {
            registered = _buckets.Count;
            foreach (var bucket in _buckets)
            {
                if (bucket.Calls <= 0)
                    continue;

                var totalMs = bucket.TotalStopwatchTicks * tickMsFactor;
                var meanMs = totalMs / bucket.Calls;
                var p99Ms = bucket.ComputeP99StopwatchTicks() * tickMsFactor;
                var bytesPerTick = safeTicks > 0 ? bucket.TotalAllocatedBytes / (double)safeTicks : 0.0;

                var roundedMeanMs = Math.Round(meanMs, 4);
                var roundedBytesPerTick = Math.Round(bytesPerTick, 2);
                if (roundedMeanMs > maxMeanMs)
                    maxMeanMs = roundedMeanMs;
                if (roundedBytesPerTick > maxBytesPerTick)
                    maxBytesPerTick = roundedBytesPerTick;

                attributedTotalMs += totalMs;
                attributedTotalBytes += bucket.TotalAllocatedBytes;

                entries.Add(new MethodProfileEntry(
                    Symbol: bucket.Symbol,
                    Mod: bucket.Mod,
                    Calls: bucket.Calls,
                    MeanMs: roundedMeanMs,
                    P99Ms: Math.Round(p99Ms, 4),
                    TotalMs: Math.Round(totalMs, 4),
                    BytesPerTick: roundedBytesPerTick));
            }
        }

        entries.Sort(static (a, b) =>
        {
            var cmp = b.TotalMs.CompareTo(a.TotalMs);
            if (cmp != 0)
                return cmp;

            cmp = b.BytesPerTick.CompareTo(a.BytesPerTick);
            if (cmp != 0)
                return cmp;

            cmp = b.P99Ms.CompareTo(a.P99Ms);
            if (cmp != 0)
                return cmp;

            return string.CompareOrdinal(a.Symbol, b.Symbol);
        });

        var totalTracked = entries.Count;
        var topMethods = totalTracked > clampedTop ? entries.GetRange(0, clampedTop) : entries;

        var unattributedMs = Math.Max(0.0, safeElapsedMs - attributedTotalMs);
        var unattributedPct = safeElapsedMs > 0.0
            ? Math.Clamp(unattributedMs / safeElapsedMs * 100.0, 0.0, 100.0)
            : 0.0;
        var unattributedBytes = Math.Max(0L, safeWindowBytes - attributedTotalBytes);
        var unattributedBytesPerTick = safeTicks > 0
            ? Math.Round(unattributedBytes / (double)safeTicks, 2)
            : 0.0;

        var unattributedSummary = string.Format(
            CultureInfo.InvariantCulture,
            "Unattributed/vanilla: {0:F2} ms ({1:F1}% of {2:F2} ms), {3:F0} B/tick",
            unattributedMs,
            unattributedPct,
            safeElapsedMs,
            unattributedBytesPerTick);

        return new MethodProfileResult(
            Enabled: true,
            Mode: mode,
            InstrumentedCount: instrumentedCount ?? registered,
            TotalTrackedMethods: totalTracked,
            TicksSampled: safeTicks,
            SampledElapsedMs: Math.Round(safeElapsedMs, 2),
            AttributedTotalMs: Math.Round(attributedTotalMs, 4),
            UnattributedMs: Math.Round(unattributedMs, 4),
            UnattributedPct: Math.Round(unattributedPct, 1),
            UnattributedBytesPerTick: unattributedBytesPerTick,
            UnattributedSummary: unattributedSummary,
            TopMethods: topMethods,
            Note: note,
            MaxMeanMs: maxMeanMs,
            MaxBytesPerTick: maxBytesPerTick);
    }

    public static int ClampTopN(int requested) =>
        requested <= 0 ? DefaultTopN : Math.Clamp(requested, 1, MaxTopN);
}

public static class MethodProfileFormatter
{
    public static string FormatCompactTable(MethodProfileResult profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"Method profile ({profile.Mode}, {profile.InstrumentedCount} instrumented, {profile.TotalTrackedMethods} active, top {profile.TopMethods.Count}):");

        if (!string.IsNullOrWhiteSpace(profile.Note))
        {
            sb.AppendLine();
            sb.Append("  Note: ").Append(profile.Note);
        }

        if (profile.TopMethods.Count > 0)
        {
            var symWidth = Math.Max("SYMBOL".Length, profile.TopMethods.Max(m => m.Symbol.Length));
            var modWidth = Math.Max("MOD".Length, profile.TopMethods.Max(m => m.Mod.Length));

            sb.AppendLine();
            sb.Append(CultureInfo.InvariantCulture,
                $"{"SYMBOL".PadRight(symWidth)}  {"MOD".PadRight(modWidth)}  {"CALLS",7}  {"MEAN_MS",9}  {"P99_MS",9}  {"B/TICK",10}");

            foreach (var entry in profile.TopMethods)
            {
                sb.AppendLine();
                sb.Append(CultureInfo.InvariantCulture,
                    $"{entry.Symbol.PadRight(symWidth)}  {entry.Mod.PadRight(modWidth)}  {entry.Calls,7}  {entry.MeanMs,9:F4}  {entry.P99Ms,9:F4}  {entry.BytesPerTick,10:F1}");
            }
        }
        else
        {
            sb.AppendLine();
            sb.Append("  (no instrumented mod methods executed during sample window)");
        }

        if (!string.IsNullOrWhiteSpace(profile.UnattributedSummary))
        {
            sb.AppendLine();
            sb.Append(profile.UnattributedSummary);
        }

        return sb.ToString();
    }

    public static MethodProfileResult? TryParseFromPerfJson(JsonElement perfResult)
    {
        if (perfResult.ValueKind != JsonValueKind.Object)
            return null;

        if (!TryGetPropertyIgnoreCase(perfResult, "method_profile", out var profileObj)
            || profileObj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        MethodProfileResult? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<MethodProfileResult>(profileObj, LinkProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (parsed is null)
            return null;

        var topMethods = parsed.TopMethods is null
            ? Array.Empty<MethodProfileEntry>()
            : parsed.TopMethods
                .Where(static e => e is not null)
                .Select(static e => e with
                {
                    Symbol = e.Symbol ?? string.Empty,
                    Mod = e.Mod ?? "unknown",
                })
                .ToArray();

        var hasEnabled = TryGetPropertyIgnoreCase(profileObj, "enabled", out _);
        var hasTotalTracked = TryGetPropertyIgnoreCase(profileObj, "total_tracked_methods", out _);

        return parsed with
        {
            Enabled = hasEnabled ? parsed.Enabled : true,
            Mode = parsed.Mode ?? "unknown",
            TotalTrackedMethods = hasTotalTracked ? parsed.TotalTrackedMethods : topMethods.Length,
            UnattributedSummary = parsed.UnattributedSummary ?? string.Empty,
            TopMethods = topMethods,
        };
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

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
}

public sealed class ReflectionHarmonyMethodPatcher : IDisposable
{
    public const string DefaultHarmonyId = "subcore.link.methodprofiler";

    private readonly struct CallTimingState(long startTimestamp, long startAllocatedBytes, int slot)
    {
        public long StartTimestamp { get; } = startTimestamp;
        public long StartAllocatedBytes { get; } = startAllocatedBytes;
        public int Slot { get; } = slot;
    }

    private sealed class ActiveDispatch(
        MethodProfileAggregator aggregator,
        ConcurrentDictionary<MethodBase, int> methodSlots)
    {
        public MethodProfileAggregator Aggregator { get; } = aggregator;
        public ConcurrentDictionary<MethodBase, int> MethodSlots { get; } = methodSlots;
    }

    private static readonly MethodInfo PrefixMethodInfo =
        typeof(ReflectionHarmonyMethodPatcher).GetMethod(
            nameof(ProfilePrefix),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo FinalizerMethodInfo =
        typeof(ReflectionHarmonyMethodPatcher).GetMethod(
            nameof(ProfileFinalizer),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static ActiveDispatch? s_activeDispatch;

    private readonly string _harmonyId;
    private readonly Type? _harmonyType;
    private readonly object? _harmonyInstance;
    private readonly List<MethodBase> _patchedMethods = [];
    private readonly ActiveDispatch _dispatch;
    private int _disposed;

    public int PatchedCount => _patchedMethods.Count;
    public bool HarmonyAvailable => _harmonyInstance is not null;

    private ReflectionHarmonyMethodPatcher(
        string harmonyId,
        Type? harmonyType,
        object? harmonyInstance,
        ActiveDispatch dispatch)
    {
        _harmonyId = harmonyId;
        _harmonyType = harmonyType;
        _harmonyInstance = harmonyInstance;
        _dispatch = dispatch;
    }

    public static Type? FindHarmonyType() => HarmonyReflectionBridge.FindHarmonyType();

    public static Type? FindHarmonyMethodType(Type harmonyType) =>
        HarmonyReflectionBridge.FindHarmonyMethodType(harmonyType);

    public static IReadOnlyList<(MethodBase PatchMethod, string Owner)> DiscoverActiveHarmonyPatchMethods(
        Type harmonyType,
        string? excludeHarmonyId = null)
    {
        var results = new List<(MethodBase PatchMethod, string Owner)>();

        var getAllPatchedMethods = harmonyType.GetMethod(
            "GetAllPatchedMethods",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        var getPatchInfo = harmonyType.GetMethod(
            "GetPatchInfo",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(MethodBase)],
            modifiers: null);

        if (getAllPatchedMethods is null || getPatchInfo is null)
            return results;

        string[] patchListProperties =
        [
            "Prefixes",
            "Postfixes",
            "Finalizers",
            "InnerPrefixes",
            "InnerPostfixes",
            "InnerFinalizers",
        ];

        var seen = new HashSet<MethodBase>();
        if (getAllPatchedMethods.Invoke(null, null) is not IEnumerable patchedTargets)
            return results;

        foreach (var item in patchedTargets)
        {
            if (item is not MethodBase target)
                continue;

            object? info;
            try
            {
                info = getPatchInfo.Invoke(null, [target]);
            }
            catch
            {
                continue;
            }

            if (info is null)
                continue;

            foreach (var propName in patchListProperties)
            {
                if (HarmonyReflectionBridge.GetMemberValue(info, propName) is not IEnumerable patches)
                    continue;

                foreach (var patch in patches)
                {
                    if (patch is null)
                        continue;

                    var owner = HarmonyReflectionBridge.GetMemberValue(patch, "owner")?.ToString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(excludeHarmonyId)
                        && string.Equals(owner, excludeHarmonyId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (HarmonyReflectionBridge.GetMemberValue(patch, "PatchMethod") is MethodBase patchMethod
                        && seen.Add(patchMethod))
                    {
                        results.Add((patchMethod, owner));
                    }
                }
            }
        }

        return results;
    }

    public static ReflectionHarmonyMethodPatcher Start(
        MethodProfileAggregator aggregator,
        IReadOnlyList<(MethodBase Method, string Symbol, string Mod)> targets,
        string harmonyId = DefaultHarmonyId,
        int maxInstrumentedMethods = 250)
    {
        ArgumentNullException.ThrowIfNull(aggregator);
        ArgumentNullException.ThrowIfNull(targets);

        var slots = new ConcurrentDictionary<MethodBase, int>();
        var dispatch = new ActiveDispatch(aggregator, slots);

        var harmonyType = FindHarmonyType();
        if (harmonyType is null)
            return new ReflectionHarmonyMethodPatcher(harmonyId, null, null, dispatch);

        var harmonyMethodType = FindHarmonyMethodType(harmonyType);
        if (harmonyMethodType is null)
            return new ReflectionHarmonyMethodPatcher(harmonyId, null, null, dispatch);

        var patchMethod = HarmonyReflectionBridge.FindPatchMethod(harmonyType, harmonyMethodType, minParams: 3);
        if (patchMethod is null)
            return new ReflectionHarmonyMethodPatcher(harmonyId, null, null, dispatch);

        object? harmonyInstance;
        try
        {
            harmonyInstance = Activator.CreateInstance(harmonyType, harmonyId);
        }
        catch
        {
            return new ReflectionHarmonyMethodPatcher(harmonyId, null, null, dispatch);
        }

        if (harmonyInstance is null)
            return new ReflectionHarmonyMethodPatcher(harmonyId, null, null, dispatch);

        if (Interlocked.CompareExchange(ref s_activeDispatch, dispatch, null) is not null)
            throw new InvalidOperationException("Another method profiling session is already active.");

        var patcher = new ReflectionHarmonyMethodPatcher(harmonyId, harmonyType, harmonyInstance, dispatch);
        try
        {
            var prefixHm = HarmonyReflectionBridge.CreateHarmonyMethod(harmonyMethodType, PrefixMethodInfo, priority: 800);
            var finalizerHm = HarmonyReflectionBridge.CreateHarmonyMethod(harmonyMethodType, FinalizerMethodInfo, priority: 0);
            if (prefixHm is null || finalizerHm is null)
            {
                patcher.Dispose();
                return patcher;
            }

            var ps = patchMethod.GetParameters();
            var prefixIdx = FindParamIndex(ps, "prefix", fallback: 1);
            var finalizerIdx = FindParamIndex(ps, "finalizer", fallback: -1);
            var postfixIdx = FindParamIndex(ps, "postfix", fallback: 2);
            var endIdx = finalizerIdx >= 0 ? finalizerIdx : postfixIdx;
            if (prefixIdx < 1 || endIdx < 1)
            {
                patcher.Dispose();
                return patcher;
            }

            var cap = Math.Max(1, maxInstrumentedMethods);
            foreach (var (method, symbol, mod) in targets)
            {
                if (patcher._patchedMethods.Count >= cap)
                    break;

                if (!IsPatchableMethod(method) || slots.ContainsKey(method))
                    continue;

                var slot = aggregator.RegisterMethod(symbol, mod);
                slots[method] = slot;

                try
                {
                    var args = new object?[ps.Length];
                    for (var i = 0; i < ps.Length; i++)
                        args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;

                    args[0] = method;
                    args[prefixIdx] = prefixHm;
                    args[endIdx] = finalizerHm;

                    patchMethod.Invoke(harmonyInstance, args);
                    patcher._patchedMethods.Add(method);
                }
                catch
                {
                    slots.TryRemove(method, out _);
                }
            }

            return patcher;
        }
        catch
        {
            patcher.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Interlocked.CompareExchange(ref s_activeDispatch, null, _dispatch);

        if (_harmonyInstance is null || _harmonyType is null)
            return;

        try
        {
            var unpatchAll = _harmonyType.GetMethod(
                "UnpatchAll",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: [typeof(string)],
                modifiers: null);
            if (unpatchAll is not null)
            {
                unpatchAll.Invoke(_harmonyInstance, [_harmonyId]);
                return;
            }

            var unpatchSelf = _harmonyType.GetMethod(
                "UnpatchSelf",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: Type.EmptyTypes,
                modifiers: null);
            if (unpatchSelf is not null)
            {
                unpatchSelf.Invoke(_harmonyInstance, null);
                return;
            }

            var unpatchSingle = _harmonyType.GetMethod(
                "Unpatch",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: [typeof(MethodBase), typeof(MethodInfo)],
                modifiers: null);
            if (unpatchSingle is not null)
            {
                foreach (var method in _patchedMethods)
                {
                    try { unpatchSingle.Invoke(_harmonyInstance, [method, PrefixMethodInfo]); } catch { }
                    try { unpatchSingle.Invoke(_harmonyInstance, [method, FinalizerMethodInfo]); } catch { }
                }
            }
        }
        catch
        {
        }
        finally
        {
            _patchedMethods.Clear();
        }
    }

    private static void ProfilePrefix(MethodBase __originalMethod, out CallTimingState __state)
    {
        var active = Volatile.Read(ref s_activeDispatch);
        if (active is null || !active.MethodSlots.TryGetValue(__originalMethod, out var slot))
        {
            __state = new CallTimingState(0, 0, -1);
            return;
        }

        __state = new CallTimingState(
            Stopwatch.GetTimestamp(),
            GC.GetAllocatedBytesForCurrentThread(),
            slot);
    }

    private static void ProfileFinalizer(CallTimingState __state)
    {
        if (__state.Slot < 0)
            return;

        var active = Volatile.Read(ref s_activeDispatch);
        if (active is null)
            return;

        var elapsedTicks = Stopwatch.GetTimestamp() - __state.StartTimestamp;
        var allocDelta = GC.GetAllocatedBytesForCurrentThread() - __state.StartAllocatedBytes;
        active.Aggregator.RecordSample(__state.Slot, elapsedTicks, allocDelta);
    }

    private static bool IsPatchableMethod(MethodBase method)
    {
        if (method is null or ConstructorInfo)
            return false;

        if (method.IsAbstract || method.IsGenericMethod || method.IsGenericMethodDefinition || method.ContainsGenericParameters)
            return false;

        var declaringType = method.DeclaringType;
        if (declaringType is null || declaringType.ContainsGenericParameters || declaringType.IsGenericTypeDefinition)
            return false;

        if (declaringType == typeof(ReflectionHarmonyMethodPatcher))
            return false;

        try
        {
            return method.GetMethodBody() is not null;
        }
        catch
        {
            return false;
        }
    }

    private static int FindParamIndex(ParameterInfo[] parameters, string name, int fallback)
    {
        for (var i = 1; i < parameters.Length; i++)
        {
            if (string.Equals(parameters[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return fallback < parameters.Length ? fallback : -1;
    }
}
