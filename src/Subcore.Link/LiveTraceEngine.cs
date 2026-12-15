using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Link;

/// <summary>Hard-capped bounds for temporary Harmony tracepoints.</summary>
public sealed record TraceOptions(
    int Limit = LiveTraceEngine.DefaultLimit,
    int TimeoutMs = LiveTraceEngine.DefaultTimeoutMs,
    int MaxBytes = LiveObjectInspector.DefaultMaxBytes)
{
    public TraceOptions Normalize() => new(
        Limit: Limit <= 0
            ? LiveTraceEngine.DefaultLimit
            : Math.Clamp(Limit, 1, LiveTraceEngine.HardMaxLimit),
        TimeoutMs: TimeoutMs <= 0
            ? LiveTraceEngine.DefaultTimeoutMs
            : Math.Clamp(TimeoutMs, LiveTraceEngine.MinTimeoutMs, LiveTraceEngine.HardMaxTimeoutMs),
        MaxBytes: MaxBytes <= 0
            ? LiveObjectInspector.DefaultMaxBytes
            : Math.Clamp(MaxBytes, LiveObjectInspector.MinMaxBytes, LiveObjectInspector.HardMaxBytes));
}

/// <summary>Compact captured invocation record for a single traced call.</summary>
public sealed record TraceCallRecord(
    double TimestampMs,
    double DurationMs,
    string[] Args,
    string? ReturnSummary,
    string? ExceptionSummary);

/// <summary>
/// Active reflection-driven Harmony 3.0 tracepoint session.
/// Guarantees idempotent auto-unpatching on completion, timeout, cancellation, or disposal.
/// </summary>
public sealed class HarmonyTraceSession : IDisposable
{
    private readonly object _harmonyInstance;
    private readonly MethodInfo _unpatchAllMethod;
    private readonly string _harmonyId;
    private readonly Stopwatch _sessionWatch;
    private readonly object _recordsLock = new();
    private readonly List<TraceCallRecord> _records = [];

    private int _observedCount;
    private int _recordedCount;
    private int _stopped;
    private volatile bool _unpatched;

    internal HarmonyTraceSession(
        MethodBase targetMethod,
        string formattedTarget,
        TraceOptions options,
        object harmonyInstance,
        MethodInfo unpatchAllMethod,
        string harmonyId)
    {
        TargetMethod = targetMethod;
        FormattedTarget = formattedTarget;
        Options = options;
        _harmonyInstance = harmonyInstance;
        _unpatchAllMethod = unpatchAllMethod;
        _harmonyId = harmonyId;
        _sessionWatch = Stopwatch.StartNew();
    }

    public MethodBase TargetMethod { get; }
    public string FormattedTarget { get; }
    public TraceOptions Options { get; }
    public string HarmonyId => _harmonyId;
    public bool Unpatched => _unpatched;
    public bool IsStopped => Volatile.Read(ref _stopped) != 0;
    public int ObservedCount => Volatile.Read(ref _observedCount);
    public int RecordedCount => Volatile.Read(ref _recordedCount);
    public double ElapsedMs => _sessionWatch.Elapsed.TotalMilliseconds;
    public bool IsLimitReached => RecordedCount >= Options.Limit;
    public bool IsTimedOut => ElapsedMs >= Options.TimeoutMs;
    public bool IsComplete => IsStopped || IsLimitReached || IsTimedOut;

    internal double GetRelativeTimestampMs() =>
        Math.Round(_sessionWatch.Elapsed.TotalMilliseconds, 3);

    internal bool TryEnterCall()
    {
        if (IsStopped)
            return false;

        Interlocked.Increment(ref _observedCount);
        return RecordedCount < Options.Limit;
    }

    internal void TryRecord(TraceCallRecord record)
    {
        if (IsStopped)
            return;

        lock (_recordsLock)
        {
            if (_records.Count >= Options.Limit)
                return;

            _records.Add(record);
            Volatile.Write(ref _recordedCount, _records.Count);
        }
    }

    /// <summary>Stops recording and unpatches this session's Harmony wrapper exactly once.</summary>
    public void StopAndUnpatch()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;

        _sessionWatch.Stop();
        LiveTraceEngine.UnregisterSession(TargetMethod, this);

        try
        {
            _unpatchAllMethod.Invoke(_harmonyInstance, [_harmonyId]);
            _unpatched = true;
        }
        catch
        {
            // Best-effort unpatch; leave _unpatched false so callers can observe if unpatch failed.
        }
    }

    /// <summary>Stops and unpatches the tracepoint and returns a strictly byte-capped JSON payload.</summary>
    public JsonElement CompleteAndBuildResult()
    {
        var timedOut = !IsLimitReached && IsTimedOut;
        var limitReached = IsLimitReached;

        StopAndUnpatch();

        List<TraceCallRecord> snapshot;
        lock (_recordsLock)
            snapshot = [.. _records];

        var observed = ObservedCount;
        var leftOut = Math.Max(0, observed - snapshot.Count);

        var callsArray = new JsonArray();
        foreach (var call in snapshot)
        {
            var argsArray = new JsonArray();
            foreach (var arg in call.Args)
                argsArray.Add(arg);

            var callObj = new JsonObject
            {
                ["timestamp_ms"] = call.TimestampMs,
                ["duration_ms"] = call.DurationMs,
                ["args"] = argsArray,
            };

            if (call.ReturnSummary is not null)
                callObj["return"] = call.ReturnSummary;

            if (call.ExceptionSummary is not null)
                callObj["exception"] = call.ExceptionSummary;

            callsArray.Add(callObj);
        }

        var envelope = new JsonObject
        {
            ["target"] = FormattedTarget,
            ["harmony_loaded"] = true,
            ["unpatched"] = _unpatched,
            ["timed_out"] = timedOut,
            ["limit_reached"] = limitReached,
            ["elapsed_ms"] = Math.Round(_sessionWatch.Elapsed.TotalMilliseconds, 3),
            ["total_observed"] = observed,
            ["left_out"] = leftOut,
            ["truncated"] = leftOut > 0,
            ["calls"] = callsArray,
        };

        return LiveObjectInspector.EnforceMaxBytes(envelope, "calls", Options.MaxBytes);
    }

    public void Dispose() => StopAndUnpatch();
}

/// <summary>
/// Reflection-only Harmony 3.0 tracepoint engine so <c>Subcore.Link</c> stays zero-external-dependency.
/// </summary>
public static class LiveTraceEngine
{
    public const int DefaultLimit = 20;
    public const int HardMaxLimit = 50;
    public const int DefaultTimeoutMs = 5000;
    public const int MinTimeoutMs = 50;
    public const int HardMaxTimeoutMs = 30_000;

    private const int MaxArgsPerCall = 8;
    private const int MaxArgSummaryChars = 48;
    private const int MaxReturnSummaryChars = 64;
    private const int MaxExceptionSummaryChars = 96;

    private const int PriorityFirst = 800;
    private const int PriorityLast = 0;

    private sealed class TraceFrame(
        HarmonyTraceSession session,
        MethodBase method,
        long startTimestamp,
        double timestampMs,
        string[] args)
    {
        public HarmonyTraceSession Session { get; } = session;
        public MethodBase Method { get; } = method;
        public long StartTimestamp { get; } = startTimestamp;
        public double TimestampMs { get; } = timestampMs;
        public string[] Args { get; } = args;
        public string? ReturnSummary { get; set; }
    }

    private static readonly ConcurrentDictionary<MethodBase, HarmonyTraceSession> ActiveSessions = new();

    [ThreadStatic]
    private static Stack<TraceFrame>? _callStack;

    private static readonly MethodInfo PrefixHook =
        typeof(LiveTraceEngine).GetMethod(nameof(TracePrefix), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo PostfixHook =
        typeof(LiveTraceEngine).GetMethod(nameof(TracePostfix), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo FinalizerHook =
        typeof(LiveTraceEngine).GetMethod(nameof(TraceFinalizer), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Attaches a temporary Harmony tracepoint to <paramref name="targetSpec"/>.</summary>
    public static HarmonyTraceSession StartTrace(string targetSpec, TraceOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(targetSpec))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'target' is required.");

        var normalized = (options ?? new TraceOptions()).Normalize();
        var targetMethod = ResolveTargetMethod(targetSpec.Trim());
        var formattedTarget = FormatMethodSignature(targetMethod);

        var (harmonyType, harmonyMethodType) = FindHarmonyTypes();
        if (harmonyType is null || harmonyMethodType is null)
        {
            throw new LinkTransportException(
                LinkErrorCodes.NotAvailable,
                "Harmony (0Harmony) is not loaded in this session; state.trace requires Harmony.");
        }

        var harmonyCtor = harmonyType.GetConstructor([typeof(string)]);
        var harmonyMethodCtor = harmonyMethodType.GetConstructor([typeof(MethodInfo)]);
        var patchMethod = FindHarmonyPatchMethod(harmonyType, harmonyMethodType);
        var unpatchAllMethod = harmonyType.GetMethod(
            "UnpatchAll",
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: [typeof(string)],
            modifiers: null);

        if (harmonyCtor is null || harmonyMethodCtor is null || patchMethod is null || unpatchAllMethod is null)
        {
            throw new LinkTransportException(
                LinkErrorCodes.NotAvailable,
                "Loaded Harmony runtime does not expose expected Patch/UnpatchAll API.");
        }

        var harmonyId = $"subcore.link.trace.{Guid.NewGuid():N}";
        var harmonyInstance = harmonyCtor.Invoke([harmonyId]);

        var session = new HarmonyTraceSession(
            targetMethod,
            formattedTarget,
            normalized,
            harmonyInstance,
            unpatchAllMethod,
            harmonyId);

        if (!ActiveSessions.TryAdd(targetMethod, session))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"A trace session is already active on '{formattedTarget}'.");
        }

        try
        {
            var prefixHm = CreateHarmonyMethod(harmonyMethodCtor, harmonyMethodType, PrefixHook, PriorityFirst);
            var canCaptureReturn = targetMethod is MethodInfo mi
                && mi.ReturnType != typeof(void)
                && !mi.ReturnType.IsByRef
                && !mi.ReturnType.IsByRefLike
                && !mi.ReturnType.IsPointer;
            var postfixHm = canCaptureReturn
                ? CreateHarmonyMethod(harmonyMethodCtor, harmonyMethodType, PostfixHook, PriorityLast)
                : null;
            var finalizerHm = CreateHarmonyMethod(harmonyMethodCtor, harmonyMethodType, FinalizerHook, PriorityLast);

            var patchParams = patchMethod.GetParameters();
            var invokeArgs = new object?[patchParams.Length];
            for (var i = 0; i < patchParams.Length; i++)
            {
                invokeArgs[i] = patchParams[i].HasDefaultValue
                    ? patchParams[i].DefaultValue
                    : patchParams[i].ParameterType.IsValueType
                        ? Activator.CreateInstance(patchParams[i].ParameterType)
                        : null;
            }

            invokeArgs[0] = targetMethod;
            if (invokeArgs.Length > 1)
                invokeArgs[1] = prefixHm;
            if (invokeArgs.Length > 2)
                invokeArgs[2] = postfixHm;
            if (invokeArgs.Length > 3)
                invokeArgs[3] = null; // transpiler
            if (invokeArgs.Length > 4)
                invokeArgs[4] = finalizerHm;

            patchMethod.Invoke(harmonyInstance, invokeArgs);
            return session;
        }
        catch (Exception ex)
        {
            ActiveSessions.TryRemove(new KeyValuePair<MethodBase, HarmonyTraceSession>(targetMethod, session));
            try { unpatchAllMethod.Invoke(harmonyInstance, [harmonyId]); } catch { }

            var inner = ex is TargetInvocationException tie && tie.InnerException is not null
                ? tie.InnerException
                : ex;

            throw new LinkTransportException(
                LinkErrorCodes.InternalError,
                $"Failed to attach Harmony tracepoint to '{formattedTarget}': {inner.Message}");
        }
    }

    /// <summary>Resolves a <c>Type.Method</c> (or <c>Type.Method(ArgType1, ...)</c>) target string to a concrete <see cref="MethodBase"/>.</summary>
    public static MethodBase ResolveTargetMethod(string targetSpec)
    {
        if (string.IsNullOrWhiteSpace(targetSpec))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Target method specification cannot be empty.");

        var spec = targetSpec.Trim();
        string[]? requestedArgTypes = null;

        var openParen = spec.IndexOf('(');
        if (openParen >= 0)
        {
            if (!spec.EndsWith(')'))
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Malformed parameter list in target '{targetSpec}'.");

            var argList = spec.Substring(openParen + 1, spec.Length - openParen - 2).Trim();
            requestedArgTypes = argList.Length == 0
                ? []
                : argList.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            spec = spec[..openParen].Trim();
        }

        string typeName;
        string methodName;

        if (spec.EndsWith("..ctor", StringComparison.Ordinal))
        {
            typeName = spec[..^6];
            methodName = ".ctor";
        }
        else if (spec.Contains(':') && !spec.Contains("::", StringComparison.Ordinal))
        {
            var colon = spec.LastIndexOf(':');
            typeName = spec[..colon].Trim();
            methodName = spec[(colon + 1)..].Trim();
        }
        else
        {
            var lastDot = spec.LastIndexOf('.');
            if (lastDot <= 0 || lastDot >= spec.Length - 1)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Invalid target '{targetSpec}'. Expected 'Namespace.Type.Method' or 'Namespace.Type.Method(ArgTypes)'.");
            }

            typeName = spec[..lastDot].Trim();
            methodName = spec[(lastDot + 1)..].Trim();
        }

        var type = LiveTypeResolver.ResolveType(typeName)
            ?? throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Type '{typeName}' not found in loaded assemblies.");

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        List<MethodBase> candidates;
        if (methodName is ".ctor" or "ctor")
        {
            candidates = type.GetConstructors(flags | BindingFlags.DeclaredOnly)
                .Cast<MethodBase>()
                .ToList();
        }
        else
        {
            candidates = FindMethodCandidates(type, methodName, flags | BindingFlags.DeclaredOnly);
            if (candidates.Count == 0)
                candidates = FindMethodCandidates(type, methodName, flags);

            // Allow tracing a property getter by property name (e.g. Type.Health -> Type.get_Health).
            if (candidates.Count == 0 && requestedArgTypes is null)
            {
                var prop = type.GetProperty(methodName, flags | BindingFlags.IgnoreCase);
                if (prop?.GetMethod is { IsAbstract: false } getter)
                    candidates.Add(getter);
            }
        }

        if (requestedArgTypes is not null)
            candidates = candidates.Where(m => ParametersMatch(m.GetParameters(), requestedArgTypes)).ToList();

        if (candidates.Count == 0)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"No patchable method matching '{targetSpec}' found on '{LiveTypeResolver.FormatTypeName(type)}'.");
        }

        if (candidates.Count > 1)
        {
            var overloads = string.Join(", ", candidates.Take(6).Select(FormatMethodSignature));
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Ambiguous method '{targetSpec}' ({candidates.Count} overloads: {overloads}). Specify parameter types to disambiguate.");
        }

        return candidates[0];
    }

    public static string FormatMethodSignature(MethodBase method)
    {
        var sb = new StringBuilder();
        if (method.DeclaringType is not null)
        {
            sb.Append(LiveTypeResolver.FormatTypeName(method.DeclaringType));
            sb.Append('.');
        }

        sb.Append(method.Name);
        sb.Append('(');

        var parameters = method.GetParameters();
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
                sb.Append(", ");
            sb.Append(LiveTypeResolver.FormatTypeName(parameters[i].ParameterType));
        }

        sb.Append(')');
        return sb.ToString();
    }

    internal static void UnregisterSession(MethodBase targetMethod, HarmonyTraceSession session) =>
        ActiveSessions.TryRemove(new KeyValuePair<MethodBase, HarmonyTraceSession>(targetMethod, session));

    private static void TracePrefix(MethodBase __originalMethod, object[] __args)
    {
        try
        {
            if (!ActiveSessions.TryGetValue(__originalMethod, out var session))
                return;

            if (!session.TryEnterCall())
                return;

            var argSummaries = SummarizeArgs(__args);
            var frame = new TraceFrame(
                session,
                __originalMethod,
                Stopwatch.GetTimestamp(),
                session.GetRelativeTimestampMs(),
                argSummaries);

            _callStack ??= new Stack<TraceFrame>(4);
            _callStack.Push(frame);
        }
        catch
        {
            // Never let trace bookkeeping errors interfere with target game methods.
        }
    }

    private static void TracePostfix(MethodBase __originalMethod, object? __result)
    {
        try
        {
            if (_callStack is not { Count: > 0 } stack)
                return;

            var top = stack.Peek();
            if (!ReferenceEquals(top.Method, __originalMethod))
                return;

            top.ReturnSummary = LiveObjectInspector.FormatCompactSummary(__result, MaxReturnSummaryChars);
        }
        catch
        {
            // Never let trace bookkeeping errors interfere with target game methods.
        }
    }

    private static Exception? TraceFinalizer(MethodBase __originalMethod, Exception? __exception)
    {
        try
        {
            if (_callStack is { Count: > 0 } stack && ReferenceEquals(stack.Peek().Method, __originalMethod))
            {
                var frame = stack.Pop();
                var durationMs = Math.Round(Stopwatch.GetElapsedTime(frame.StartTimestamp).TotalMilliseconds, 4);
                string? exceptionSummary = null;
                if (__exception is not null)
                {
                    var msg = __exception.Message ?? string.Empty;
                    if (msg.Length > MaxExceptionSummaryChars)
                        msg = string.Concat(msg.AsSpan(0, MaxExceptionSummaryChars - 3), "...");
                    exceptionSummary = $"{__exception.GetType().Name}: {msg}";
                }

                frame.Session.TryRecord(new TraceCallRecord(
                    frame.TimestampMs,
                    durationMs,
                    frame.Args,
                    frame.ReturnSummary,
                    exceptionSummary));
            }
        }
        catch
        {
            // Never let trace bookkeeping errors interfere with target game methods.
        }

        return __exception;
    }

    private static string[] SummarizeArgs(object?[]? args)
    {
        if (args is null || args.Length == 0)
            return [];

        var take = Math.Min(args.Length, MaxArgsPerCall);
        var result = new string[take];
        for (var i = 0; i < take; i++)
            result[i] = LiveObjectInspector.FormatCompactSummary(args[i], MaxArgSummaryChars);

        return result;
    }

    private static List<MethodBase> FindMethodCandidates(Type type, string methodName, BindingFlags flags)
    {
        var exact = new List<MethodBase>();
        var insensitive = new List<MethodBase>();

        foreach (var method in type.GetMethods(flags))
        {
            if (method.IsAbstract || method.IsGenericMethodDefinition)
                continue;

            if (string.Equals(method.Name, methodName, StringComparison.Ordinal))
                exact.Add(method);
            else if (string.Equals(method.Name, methodName, StringComparison.OrdinalIgnoreCase))
                insensitive.Add(method);
        }

        return exact.Count > 0 ? exact : insensitive;
    }

    private static bool ParametersMatch(ParameterInfo[] parameters, string[] requestedTypes)
    {
        if (parameters.Length != requestedTypes.Length)
            return false;

        for (var i = 0; i < parameters.Length; i++)
        {
            var pType = parameters[i].ParameterType;
            if (pType.IsByRef)
                pType = pType.GetElementType() ?? pType;

            var req = requestedTypes[i].Trim();
            var resolvedReq = LiveTypeResolver.ResolveType(req);
            if (resolvedReq is not null && pType == resolvedReq)
                continue;

            if (string.Equals(pType.Name, req, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pType.FullName, req, StringComparison.OrdinalIgnoreCase)
                || string.Equals(LiveTypeResolver.FormatTypeName(pType), req, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static (Type? HarmonyType, Type? HarmonyMethodType) FindHarmonyTypes()
    {
        Type? harmonyType = null;
        Type? harmonyMethodType = null;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            harmonyType ??= assembly.GetType("HarmonyLib.Harmony", throwOnError: false);
            harmonyMethodType ??= assembly.GetType("HarmonyLib.HarmonyMethod", throwOnError: false);
            if (harmonyType is not null && harmonyMethodType is not null)
                break;
        }

        return (harmonyType, harmonyMethodType);
    }

    private static MethodInfo? FindHarmonyPatchMethod(Type harmonyType, Type harmonyMethodType)
    {
        foreach (var method in harmonyType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!string.Equals(method.Name, "Patch", StringComparison.Ordinal))
                continue;

            var parameters = method.GetParameters();
            if (parameters.Length >= 5
                && parameters[0].ParameterType == typeof(MethodBase)
                && parameters[1].ParameterType == harmonyMethodType
                && parameters[2].ParameterType == harmonyMethodType
                && parameters[3].ParameterType == harmonyMethodType
                && parameters[4].ParameterType == harmonyMethodType)
            {
                return method;
            }
        }

        return null;
    }

    private static object CreateHarmonyMethod(
        ConstructorInfo ctor,
        Type harmonyMethodType,
        MethodInfo method,
        int priority)
    {
        var hm = ctor.Invoke([method]);
        var priorityField = harmonyMethodType.GetField("priority", BindingFlags.Public | BindingFlags.Instance);
        priorityField?.SetValue(hm, priority);
        return hm;
    }
}
