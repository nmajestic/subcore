using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Subcore.Core.Link;

/// <summary>Rectangle in RimWorld IMGUI logical coordinates.</summary>
public sealed record UiRect(double X, double Y, double Width, double Height)
{
    [JsonIgnore]
    public double Right => X + Width;

    [JsonIgnore]
    public double Bottom => Y + Height;

    [JsonIgnore]
    public bool IsDegenerate =>
        double.IsNaN(X)
        || double.IsNaN(Y)
        || double.IsNaN(Width)
        || double.IsNaN(Height)
        || double.IsInfinity(X)
        || double.IsInfinity(Y)
        || double.IsInfinity(Width)
        || double.IsInfinity(Height)
        || Width <= 0
        || Height <= 0;
}

/// <summary>Compact representation of a reflected IMGUI widget or scroll/label field inside a window.</summary>
public sealed record UiWidgetNode(
    string Kind,
    string Name,
    UiRect? Rect = null,
    string? Text = null,
    double? ScrollX = null,
    double? ScrollY = null);

/// <summary>Compact representation of an open RimWorld <c>Verse.Window</c>.</summary>
public sealed record UiWindowNode(
    int Index,
    string Type,
    string Name,
    UiRect Rect,
    string Layer,
    bool DoCloseX,
    bool ForcePause,
    bool Draggable,
    bool Resizeable,
    string? Title = null,
    IReadOnlyList<UiWidgetNode>? Widgets = null);

/// <summary>Geometric layout diagnostic emitted by <see cref="UiLayoutAnalyzer"/>.</summary>
public sealed record UiLayoutWarning(
    string Code,
    string Severity,
    string Target,
    string Message,
    string? RelatedTarget = null);

/// <summary>Raw UI layout snapshot collected from <c>Find.WindowStack</c> (or test fixtures).</summary>
public sealed record UiLayoutSnapshot(
    double ScreenWidth,
    double ScreenHeight,
    double UiScale,
    IReadOnlyList<UiWindowNode> Windows);

/// <summary>Filtering and bounding options for <see cref="UiLayoutAnalyzer.Analyze"/>.</summary>
public sealed record UiLayoutOptions(
    string? WindowFilter = null,
    int MaxWindows = UiLayoutAnalyzer.DefaultMaxWindows,
    int MaxWidgets = UiLayoutAnalyzer.DefaultMaxWidgets,
    int MaxWarnings = UiLayoutAnalyzer.DefaultMaxWarnings);

/// <summary>Bounded IMGUI layout tree and geometric diagnostic report.</summary>
public sealed record UiLayoutReport(
    bool Ok,
    double ScreenWidth,
    double ScreenHeight,
    double UiScale,
    int TotalWindows,
    int ReturnedWindows,
    int LeftOut,
    int TotalWidgets,
    int ReturnedWidgets,
    int WidgetsLeftOut,
    IReadOnlyList<UiWindowNode> Windows,
    IReadOnlyList<UiLayoutWarning> Warnings,
    int WarningsLeftOut,
    string Summary);

/// <summary>
/// Pure-BCL geometric layout analyzer for RimWorld IMGUI windows and widgets.
/// Detects out-of-viewport clipping, off-screen windows, overlapping sibling rects, and
/// zero/negative size rects while keeping output strictly bounded for low token usage.
/// </summary>
public static class UiLayoutAnalyzer
{
    public const int DefaultMaxWindows = 20;
    public const int DefaultMaxWidgets = 60;
    public const int DefaultMaxWarnings = 30;

    public const string CodeZeroOrNegativeRect = "zero_or_negative_rect";
    public const string CodeOffscreen = "offscreen";
    public const string CodeClipped = "clipped";
    public const string CodeOverlap = "overlap";

    private const double Epsilon = 0.5;

    private static readonly JsonSerializerOptions SnakeCaseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>Analyzes <paramref name="snapshot"/> and returns a bounded <see cref="UiLayoutReport"/>.</summary>
    public static UiLayoutReport Analyze(UiLayoutSnapshot snapshot, UiLayoutOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var opts = options ?? new UiLayoutOptions();
        var maxWindows = opts.MaxWindows < 0 ? DefaultMaxWindows : opts.MaxWindows;
        var maxWidgets = opts.MaxWidgets < 0 ? DefaultMaxWidgets : opts.MaxWidgets;
        var maxWarnings = opts.MaxWarnings < 0 ? DefaultMaxWarnings : opts.MaxWarnings;

        var sourceWindows = snapshot.Windows ?? [];
        var filtered = FilterWindows(sourceWindows, opts.WindowFilter);
        var totalWindows = filtered.Count;

        var selectedCount = Math.Min(totalWindows, maxWindows);
        var selected = filtered.GetRange(0, selectedCount);
        var leftOut = Math.Max(0, totalWindows - selectedCount);

        var allWarnings = new List<UiLayoutWarning>();
        var boundedWindows = new List<UiWindowNode>(selectedCount);
        var totalWidgets = 0;
        var returnedWidgets = 0;

        var hasViewport = double.IsFinite(snapshot.ScreenWidth)
            && double.IsFinite(snapshot.ScreenHeight)
            && snapshot.ScreenWidth > 0
            && snapshot.ScreenHeight > 0;

        for (var i = 0; i < selected.Count; i++)
        {
            var win = selected[i];
            var winTarget = FormatWindowTarget(win);

            CheckWindowRect(win, winTarget, snapshot.ScreenWidth, snapshot.ScreenHeight, hasViewport, allWarnings);

            var widgets = win.Widgets;
            IReadOnlyList<UiWidgetNode>? emittedWidgets = null;
            if (widgets is { Count: > 0 })
            {
                totalWidgets += widgets.Count;
                CheckWindowWidgets(winTarget, widgets, allWarnings);

                var remainingWidgetBudget = Math.Max(0, maxWidgets - returnedWidgets);
                if (remainingWidgetBudget > 0)
                {
                    var count = Math.Min(widgets.Count, remainingWidgetBudget);
                    var sanitizedWidgets = new List<UiWidgetNode>(count);
                    for (var w = 0; w < count; w++)
                        sanitizedWidgets.Add(SanitizeWidget(widgets[w]));
                    emittedWidgets = sanitizedWidgets;
                    returnedWidgets += count;
                }
            }

            boundedWindows.Add(SanitizeWindow(win, emittedWidgets));
        }

        CheckSiblingWindowOverlaps(selected, allWarnings);

        var widgetsLeftOut = Math.Max(0, totalWidgets - returnedWidgets);
        var warningCount = Math.Min(allWarnings.Count, maxWarnings);
        var emittedWarnings = warningCount == allWarnings.Count
            ? allWarnings
            : allWarnings.GetRange(0, warningCount);
        var warningsLeftOut = Math.Max(0, allWarnings.Count - warningCount);

        var screenWidth = Round1(snapshot.ScreenWidth);
        var screenHeight = Round1(snapshot.ScreenHeight);
        var uiScale = Round2(snapshot.UiScale);

        var summary = BuildCompactSummary(
            screenWidth,
            screenHeight,
            uiScale,
            totalWindows,
            boundedWindows.Count,
            leftOut,
            allWarnings.Count);

        return new UiLayoutReport(
            Ok: true,
            ScreenWidth: screenWidth,
            ScreenHeight: screenHeight,
            UiScale: uiScale,
            TotalWindows: totalWindows,
            ReturnedWindows: boundedWindows.Count,
            LeftOut: leftOut,
            TotalWidgets: totalWidgets,
            ReturnedWidgets: returnedWidgets,
            WidgetsLeftOut: widgetsLeftOut,
            Windows: boundedWindows,
            Warnings: emittedWarnings,
            WarningsLeftOut: warningsLeftOut,
            Summary: summary);
    }

    /// <summary>Formats a crisp multi-line human-readable layout tree summary for CLI output.</summary>
    public static string FormatHumanSummary(UiLayoutReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.Append(report.Summary);

        if (report.Windows.Count == 0)
        {
            sb.AppendLine();
            sb.Append("  (no open windows)");
        }
        else
        {
            foreach (var w in report.Windows)
            {
                sb.AppendLine();
                sb.Append(CultureInfo.InvariantCulture, $"  [{w.Index}] {w.Name} ({w.Layer}) rect=({w.Rect.X:0.#},{w.Rect.Y:0.#} {w.Rect.Width:0.#}x{w.Rect.Height:0.#})");

                var flags = FormatWindowFlags(w);
                if (flags.Length > 0)
                    sb.Append(" flags=[").Append(flags).Append(']');

                if (!string.IsNullOrWhiteSpace(w.Title))
                    sb.Append(" title=\"").Append(w.Title).Append('"');

                if (w.Widgets is { Count: > 0 })
                {
                    foreach (var widget in w.Widgets)
                    {
                        sb.AppendLine();
                        sb.Append("    - ").Append(widget.Kind).Append(' ').Append(widget.Name);
                        if (widget.Rect is { } r)
                            sb.Append(CultureInfo.InvariantCulture, $" rect=({r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#})");
                        if (widget.ScrollX.HasValue || widget.ScrollY.HasValue)
                            sb.Append(CultureInfo.InvariantCulture, $" scroll=({widget.ScrollX ?? 0:0.#},{widget.ScrollY ?? 0:0.#})");
                        if (!string.IsNullOrWhiteSpace(widget.Text))
                            sb.Append(" \"").Append(widget.Text).Append('"');
                    }
                }
            }

            if (report.LeftOut > 0)
            {
                sb.AppendLine();
                sb.Append(CultureInfo.InvariantCulture, $"  ... (+{report.LeftOut} window(s) left out)");
            }

            if (report.WidgetsLeftOut > 0)
            {
                sb.AppendLine();
                sb.Append(CultureInfo.InvariantCulture, $"  ... (+{report.WidgetsLeftOut} widget(s) left out)");
            }
        }

        if (report.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.Append("Warnings:");
            foreach (var warning in report.Warnings)
            {
                sb.AppendLine();
                sb.Append(CultureInfo.InvariantCulture, $"  [{warning.Severity}] {warning.Target} ({warning.Code}): {warning.Message}");
            }

            if (report.WarningsLeftOut > 0)
            {
                sb.AppendLine();
                sb.Append(CultureInfo.InvariantCulture, $"  ... (+{report.WarningsLeftOut} warning(s) left out)");
            }
        }

        return sb.ToString();
    }

    /// <summary>Attempts to deserialize a <see cref="UiLayoutReport"/> from a Link JSON response payload.</summary>
    public static UiLayoutReport? TryDeserializeReport(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        try
        {
            return element.Deserialize<UiLayoutReport>(SnakeCaseJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<UiWindowNode> FilterWindows(IReadOnlyList<UiWindowNode> windows, string? windowFilter)
    {
        var result = new List<UiWindowNode>(windows.Count);
        var hasFilter = !string.IsNullOrWhiteSpace(windowFilter);
        var query = hasFilter ? windowFilter!.Trim() : string.Empty;

        for (var i = 0; i < windows.Count; i++)
        {
            var win = windows[i];
            if (!hasFilter
                || win.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || win.Type.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (win.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                result.Add(win);
            }
        }

        return result;
    }

    private static void CheckWindowRect(
        UiWindowNode win,
        string target,
        double screenWidth,
        double screenHeight,
        bool hasViewport,
        List<UiLayoutWarning> warnings)
    {
        var r = win.Rect;
        if (r.IsDegenerate)
        {
            var isNonFinite = !double.IsFinite(r.X)
                || !double.IsFinite(r.Y)
                || !double.IsFinite(r.Width)
                || !double.IsFinite(r.Height);
            var message = isNonFinite
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "Window rect has non-finite coordinates ({0:0.#},{1:0.#} {2:0.#}x{3:0.#}).",
                    r.X,
                    r.Y,
                    r.Width,
                    r.Height)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "Window rect has non-positive size ({0:0.#}x{1:0.#}).",
                    r.Width,
                    r.Height);
            warnings.Add(new UiLayoutWarning(
                CodeZeroOrNegativeRect,
                "error",
                target,
                message));
            return;
        }

        if (!hasViewport)
            return;

        if (r.Right <= Epsilon || r.Bottom <= Epsilon || r.X >= screenWidth - Epsilon || r.Y >= screenHeight - Epsilon)
        {
            warnings.Add(new UiLayoutWarning(
                CodeOffscreen,
                "warning",
                target,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Window rect ({0:0.#},{1:0.#} {2:0.#}x{3:0.#}) is completely outside viewport {4:0.#}x{5:0.#}.",
                    r.X,
                    r.Y,
                    r.Width,
                    r.Height,
                    screenWidth,
                    screenHeight)));
            return;
        }

        var clippedEdges = new List<string>(4);
        if (r.X < -Epsilon)
            clippedEdges.Add("left");
        if (r.Y < -Epsilon)
            clippedEdges.Add("top");
        if (r.Right > screenWidth + Epsilon)
            clippedEdges.Add("right");
        if (r.Bottom > screenHeight + Epsilon)
            clippedEdges.Add("bottom");

        if (clippedEdges.Count > 0)
        {
            warnings.Add(new UiLayoutWarning(
                CodeClipped,
                "warning",
                target,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Window clips outside {0:0.#}x{1:0.#} viewport on {2} edge(s).",
                    screenWidth,
                    screenHeight,
                    string.Join(", ", clippedEdges))));
        }
    }

    private static void CheckWindowWidgets(
        string winTarget,
        IReadOnlyList<UiWidgetNode> widgets,
        List<UiLayoutWarning> warnings)
    {
        var validRectWidgets = new List<(string Target, UiWidgetNode Node, UiRect Rect)>();

        for (var i = 0; i < widgets.Count; i++)
        {
            var widget = widgets[i];
            if (widget.Rect is not { } rect)
                continue;

            var widgetTarget = $"{winTarget}.{widget.Name}";
            if (rect.IsDegenerate)
            {
                var isNonFinite = !double.IsFinite(rect.X)
                    || !double.IsFinite(rect.Y)
                    || !double.IsFinite(rect.Width)
                    || !double.IsFinite(rect.Height);
                var message = isNonFinite
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "Widget rect has non-finite coordinates ({0:0.#},{1:0.#} {2:0.#}x{3:0.#}).",
                        rect.X,
                        rect.Y,
                        rect.Width,
                        rect.Height)
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        "Widget rect has non-positive size ({0:0.#}x{1:0.#}).",
                        rect.Width,
                        rect.Height);
                warnings.Add(new UiLayoutWarning(
                    CodeZeroOrNegativeRect,
                    "error",
                    widgetTarget,
                    message));
                continue;
            }

            validRectWidgets.Add((widgetTarget, widget, rect));
        }

        for (var i = 0; i < validRectWidgets.Count; i++)
        {
            var a = validRectWidgets[i];
            for (var j = i + 1; j < validRectWidgets.Count; j++)
            {
                var b = validRectWidgets[j];
                if (TryComputeOverlap(a.Rect, b.Rect, out var overlapW, out var overlapH))
                {
                    warnings.Add(new UiLayoutWarning(
                        CodeOverlap,
                        "warning",
                        a.Target,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "Overlaps sibling widget '{0}' by {1:0.#}x{2:0.#}.",
                            b.Node.Name,
                            overlapW,
                            overlapH),
                        RelatedTarget: b.Target));
                }
            }
        }
    }

    private static void CheckSiblingWindowOverlaps(
        IReadOnlyList<UiWindowNode> windows,
        List<UiLayoutWarning> warnings)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            var a = windows[i];
            if (a.Rect.IsDegenerate)
                continue;

            var targetA = FormatWindowTarget(a);
            for (var j = i + 1; j < windows.Count; j++)
            {
                var b = windows[j];
                if (b.Rect.IsDegenerate)
                    continue;

                if (!string.Equals(a.Layer ?? string.Empty, b.Layer ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (TryComputeOverlap(a.Rect, b.Rect, out var overlapW, out var overlapH))
                {
                    var targetB = FormatWindowTarget(b);
                    warnings.Add(new UiLayoutWarning(
                        CodeOverlap,
                        "warning",
                        targetA,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "Overlaps sibling window {0} on layer '{1}' by {2:0.#}x{3:0.#}.",
                            targetB,
                            a.Layer,
                            overlapW,
                            overlapH),
                        RelatedTarget: targetB));
                }
            }
        }
    }

    private static bool TryComputeOverlap(UiRect a, UiRect b, out double width, out double height)
    {
        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        var right = Math.Min(a.Right, b.Right);
        var bottom = Math.Min(a.Bottom, b.Bottom);

        width = right - left;
        height = bottom - top;
        return width > Epsilon && height > Epsilon;
    }

    private static string FormatWindowTarget(UiWindowNode win) =>
        string.Format(CultureInfo.InvariantCulture, "[{0}] {1}", win.Index, win.Name);

    private static string FormatWindowFlags(UiWindowNode win)
    {
        var flags = new List<string>(4);
        if (win.DoCloseX)
            flags.Add("closeX");
        if (win.ForcePause)
            flags.Add("pause");
        if (win.Draggable)
            flags.Add("drag");
        if (win.Resizeable)
            flags.Add("resize");
        return string.Join(',', flags);
    }

    private static string BuildCompactSummary(
        double screenWidth,
        double screenHeight,
        double uiScale,
        int totalWindows,
        int returnedWindows,
        int leftOut,
        int warningCount)
    {
        var leftOutSuffix = leftOut > 0
            ? string.Format(CultureInfo.InvariantCulture, " ({0} shown, {1} left out)", returnedWindows, leftOut)
            : string.Empty;
        return string.Format(
            CultureInfo.InvariantCulture,
            "UI tree: {0} window(s){1}, viewport {2:0.#}x{3:0.#} (scale {4:0.##}x), {5} warning(s)",
            totalWindows,
            leftOutSuffix,
            screenWidth,
            screenHeight,
            uiScale,
            warningCount);
    }

    private static UiWindowNode SanitizeWindow(UiWindowNode win, IReadOnlyList<UiWidgetNode>? emittedWidgets) =>
        win with
        {
            Rect = SanitizeRect(win.Rect),
            Widgets = emittedWidgets,
        };

    private static UiWidgetNode SanitizeWidget(UiWidgetNode widget) =>
        widget with
        {
            Rect = widget.Rect is { } rect ? SanitizeRect(rect) : null,
            ScrollX = SanitizeNullable(widget.ScrollX),
            ScrollY = SanitizeNullable(widget.ScrollY),
        };

    private static UiRect SanitizeRect(UiRect rect) =>
        new(
            SanitizeFinite(rect.X),
            SanitizeFinite(rect.Y),
            SanitizeFinite(rect.Width),
            SanitizeFinite(rect.Height));

    private static double SanitizeFinite(double value) =>
        double.IsFinite(value) ? value : 0.0;

    private static double? SanitizeNullable(double? value) =>
        value is { } v ? SanitizeFinite(v) : null;

    private static double Round1(double value) =>
        double.IsFinite(value) ? Math.Round(value, 1, MidpointRounding.AwayFromZero) : 0.0;

    private static double Round2(double value) =>
        double.IsFinite(value) ? Math.Round(value, 2, MidpointRounding.AwayFromZero) : 0.0;
}
