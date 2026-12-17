using System.Text.Json;
using Subcore.Core.Link;

namespace Subcore.Link;

public sealed record StatePerfRequest(
    int SampleMs = PerfContracts.DefaultSampleMs,
    int SampleTicks = 0,
    bool ProfileMethods = false,
    int Top = MethodProfileAggregator.DefaultTopN);

public sealed record PerfTickListsInfo(
    int? Normal,
    int? Rare,
    int? Long,
    int MapThings,
    int MapPawns);

public sealed record PerfComponentEntry(
    string Type,
    string? Assembly);

public sealed record PerfComponentsInfo(
    double ProbeMs,
    CappedListResult<PerfComponentEntry> MapComponents,
    CappedListResult<PerfComponentEntry> GameComponents);

public sealed record PerfMemoryInfo(
    double ManagedMb,
    double WorkingSetMb,
    int GcGen0,
    int GcGen1,
    int GcGen2);

public sealed record StatePerfResponse(
    double CurrentTps,
    double MeanTps,
    double MinTps,
    double TargetTps,
    int TicksSampled,
    double ElapsedMs,
    int TicksGame,
    bool Paused,
    string TimeSpeed,
    PerfTickListsInfo TickLists,
    PerfComponentsInfo Components,
    PerfMemoryInfo Memory,
    MethodProfileResult? MethodProfile = null);

public static class PerfContracts
{
    public const int DefaultSampleMs = 500;
    public const int MaxSampleMs = 5000;
    public const int MaxSampleTicks = 600;
    public const int ComponentCap = 30;
    public const float BaseTicksPerSecond = 60f;

    public static StatePerfRequest ParseRequest(JsonElement? parameters)
    {
        var sampleMs = Math.Clamp(LinkJsonParams.GetInt(parameters, "sample_ms", DefaultSampleMs), 0, MaxSampleMs);
        var sampleTicks = Math.Clamp(LinkJsonParams.GetInt(parameters, "sample_ticks", 0), 0, MaxSampleTicks);
        var profileMethods = LinkJsonParams.GetBool(parameters, "profile_methods", defaultValue: false);
        var topN = MethodProfileAggregator.ClampTopN(LinkJsonParams.GetInt(parameters, "top", MethodProfileAggregator.DefaultTopN));
        return new StatePerfRequest(sampleMs, sampleTicks, profileMethods, topN);
    }

    public static StatePerfResponse BuildResponse(
        int ticksSampled,
        double elapsedMs,
        int ticksGame,
        bool paused,
        string timeSpeed,
        float tickRateMultiplier,
        bool hasTpsSample,
        double lastInstantTps,
        double minObservedTps,
        PerfTickListsInfo tickLists,
        PerfComponentsInfo components,
        PerfMemoryInfo memory,
        MethodProfileResult? methodProfile)
    {
        var elapsedSec = elapsedMs / 1000.0;
        var meanTps = elapsedSec > 0 && ticksSampled > 0 ? ticksSampled / elapsedSec : 0.0;
        var currentTps = hasTpsSample ? lastInstantTps : meanTps;
        var minTps = hasTpsSample ? minObservedTps : 0.0;
        var targetTps = !paused ? Math.Round(BaseTicksPerSecond * tickRateMultiplier, 2) : 0.0;

        return new StatePerfResponse(
            CurrentTps: Math.Round(currentTps, 2),
            MeanTps: Math.Round(meanTps, 2),
            MinTps: Math.Round(minTps, 2),
            TargetTps: targetTps,
            TicksSampled: ticksSampled,
            ElapsedMs: Math.Round(elapsedMs, 2),
            TicksGame: ticksGame,
            Paused: paused,
            TimeSpeed: timeSpeed,
            TickLists: tickLists,
            Components: components,
            Memory: memory,
            MethodProfile: methodProfile);
    }
}

public sealed record StateInspectRequest(
    string Path,
    InspectOptions Options);

public sealed record StateEvalRequest(
    string Expr,
    EvalOptions Options);

public sealed record StateTraceRequest(
    string Target,
    TraceOptions Options);

public static class InspectContracts
{
    public static StateInspectRequest ParseInspect(JsonElement? parameters)
    {
        var path = LinkJsonParams.GetString(parameters, "path");
        if (string.IsNullOrWhiteSpace(path))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'path' is required.");

        var maxDepth = LinkJsonParams.GetInt(parameters, "max_depth", LiveObjectInspector.DefaultMaxDepth);
        var maxItems = LinkJsonParams.GetInt(parameters, "max_items", LiveObjectInspector.DefaultMaxItems);
        var maxBytes = LinkJsonParams.GetInt(parameters, "max_bytes", LiveObjectInspector.DefaultMaxBytes);

        return new StateInspectRequest(path, new InspectOptions(maxDepth, maxItems, maxBytes));
    }

    public static StateEvalRequest ParseEval(JsonElement? parameters)
    {
        var expr = LinkJsonParams.GetString(parameters, "expr");
        if (string.IsNullOrWhiteSpace(expr))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'expr' is required.");

        var maxDepth = LinkJsonParams.GetInt(parameters, "max_depth", LiveObjectInspector.DefaultMaxDepth);
        var maxItems = LinkJsonParams.GetInt(parameters, "max_items", LiveObjectInspector.DefaultMaxItems);
        var maxBytes = LinkJsonParams.GetInt(parameters, "max_bytes", LiveObjectInspector.DefaultMaxBytes);
        var timeoutMs = LinkJsonParams.GetInt(parameters, "timeout_ms", LiveExpressionEvaluator.DefaultTimeoutMs);

        return new StateEvalRequest(expr, new EvalOptions(maxDepth, maxItems, maxBytes, timeoutMs));
    }

    public static StateTraceRequest ParseTrace(JsonElement? parameters)
    {
        var target = LinkJsonParams.GetString(parameters, "target");
        if (string.IsNullOrWhiteSpace(target))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'target' is required.");

        var limit = LinkJsonParams.GetInt(parameters, "limit", LiveTraceEngine.DefaultLimit);
        var timeoutMs = LinkJsonParams.GetInt(parameters, "timeout_ms", LiveTraceEngine.DefaultTimeoutMs);
        var maxBytes = LinkJsonParams.GetInt(parameters, "max_bytes", LiveObjectInspector.DefaultMaxBytes);

        return new StateTraceRequest(target, new TraceOptions(limit, timeoutMs, maxBytes));
    }
}

public static class UiTreeContracts
{
    public const int MaxWindowsCap = 200;
    public const int MaxWidgetsCap = 500;
    public const int MaxLabelLength = 60;

    public static UiLayoutOptions ParseRequest(JsonElement? parameters)
    {
        var windowFilter = LinkJsonParams.GetString(parameters, "window");
        var rawLimit = LinkJsonParams.HasProperty(parameters, "limit")
            ? LinkJsonParams.GetInt(parameters, "limit", UiLayoutAnalyzer.DefaultMaxWindows)
            : LinkJsonParams.GetInt(parameters, "max_windows", UiLayoutAnalyzer.DefaultMaxWindows);
        var maxWindows = Math.Clamp(rawLimit, 0, MaxWindowsCap);
        var maxWidgets = Math.Clamp(
            LinkJsonParams.GetInt(parameters, "max_widgets", UiLayoutAnalyzer.DefaultMaxWidgets),
            0,
            MaxWidgetsCap);

        return new UiLayoutOptions(
            WindowFilter: windowFilter,
            MaxWindows: maxWindows,
            MaxWidgets: maxWidgets);
    }

    public static string? TruncateLabel(string? text, int maxLength = MaxLabelLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var trimmed = text.Trim().Replace('\r', ' ').Replace('\n', ' ');
        return trimmed.Length <= maxLength
            ? trimmed
            : trimmed[..(maxLength - 3)] + "...";
    }
}
