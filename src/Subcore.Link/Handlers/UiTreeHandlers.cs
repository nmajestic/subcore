using System.Reflection;
using Subcore.Core.Link;
using UnityEngine;
using Verse;

namespace Subcore.Link.Handlers;

internal sealed class UiTreeCommandModule : ILinkCommandModule
{
    private const int MaxWidgetsPerWindow = 20;

    private static readonly string[] LabelFieldHints =
    [
        "label",
        "title",
        "header",
        "text",
        "search",
        "filter",
    ];

    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register(LinkMethods.StateUiTree, HandleUiTree, requiresPlaying: false);
    }

    private static UiLayoutReport HandleUiTree(LinkCommandContext ctx)
    {
        var options = UiTreeContracts.ParseRequest(ctx.Params);

        var uiScale = float.IsFinite(Prefs.UIScale) && Prefs.UIScale > 0f ? Prefs.UIScale : 1f;
        var screenWidth = UI.screenWidth > 0
            ? (double)UI.screenWidth
            : (Screen.width > 0 ? Screen.width / uiScale : 0d);
        var screenHeight = UI.screenHeight > 0
            ? (double)UI.screenHeight
            : (Screen.height > 0 ? Screen.height / uiScale : 0d);

        var openWindows = Find.WindowStack?.Windows;
        var nodes = new List<UiWindowNode>();

        if (openWindows is not null)
        {
            for (var i = 0; i < openWindows.Count; i++)
            {
                var window = openWindows[i];
                if (window is null)
                    continue;

                var type = window.GetType();
                var rect = window.windowRect;
                var title = UiTreeContracts.TruncateLabel(window.optionalTitle);
                var widgets = ExtractWidgets(window);

                nodes.Add(new UiWindowNode(
                    Index: i,
                    Type: type.FullName ?? type.Name,
                    Name: type.Name,
                    Rect: ToUiRect(rect),
                    Layer: window.layer.ToString(),
                    DoCloseX: window.doCloseX,
                    ForcePause: window.forcePause,
                    Draggable: window.draggable,
                    Resizeable: window.resizeable,
                    Title: title,
                    Widgets: widgets.Count > 0 ? widgets : null));
            }
        }

        var snapshot = new UiLayoutSnapshot(screenWidth, screenHeight, uiScale, nodes);
        return UiLayoutAnalyzer.Analyze(snapshot, options);
    }

    private static List<UiWidgetNode> ExtractWidgets(Window window)
    {
        var widgets = new List<UiWidgetNode>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        TryAddCommonSearchWidget(window, widgets, seenNames);

        for (var current = window.GetType();
             current is not null && current != typeof(Window) && current != typeof(object);
             current = current.BaseType)
        {
            FieldInfo[] fields;
            try
            {
                fields = current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            }
            catch
            {
                break;
            }

            for (var i = 0; i < fields.Length && widgets.Count < MaxWidgetsPerWindow; i++)
            {
                var field = fields[i];
                if (field.IsStatic || field.Name.StartsWith("<", StringComparison.Ordinal))
                    continue;

                if (!seenNames.Add(field.Name))
                    continue;

                TryInspectField(window, field, widgets);
            }

            if (widgets.Count >= MaxWidgetsPerWindow)
                break;
        }

        return widgets;
    }

    private static void TryAddCommonSearchWidget(Window window, List<UiWidgetNode> widgets, HashSet<string> seenNames)
    {
        try
        {
            var searchWidget = window.CommonSearchWidget;
            if (searchWidget is null)
                return;

            string? queryText = null;
            var filterField = searchWidget.GetType().GetField("filter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var filterObj = filterField?.GetValue(searchWidget);
            if (filterObj is not null)
            {
                var textProp = filterObj.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public);
                queryText = UiTreeContracts.TruncateLabel(textProp?.GetValue(filterObj) as string);
            }

            if (seenNames.Add("CommonSearchWidget"))
            {
                widgets.Add(new UiWidgetNode(
                    Kind: "search",
                    Name: "CommonSearchWidget",
                    Text: queryText));
            }
        }
        catch
        {
        }
    }

    private static void TryInspectField(Window window, FieldInfo field, List<UiWidgetNode> widgets)
    {
        try
        {
            var fieldType = field.FieldType;

            if (fieldType == typeof(Vector2) && ContainsAnyIgnoreCase(field.Name, "scroll"))
            {
                var value = (Vector2)field.GetValue(window)!;
                widgets.Add(new UiWidgetNode(
                    Kind: "scroll_view",
                    Name: field.Name,
                    ScrollX: Round1(value.x),
                    ScrollY: Round1(value.y)));
                return;
            }

            if (fieldType == typeof(Rect))
            {
                var rect = (Rect)field.GetValue(window)!;
                if (IsZeroRect(rect))
                    return;

                widgets.Add(new UiWidgetNode(
                    Kind: "rect",
                    Name: field.Name,
                    Rect: ToUiRect(rect)));
                return;
            }

            if (fieldType == typeof(string) && ContainsAnyIgnoreCase(field.Name, LabelFieldHints))
            {
                var text = UiTreeContracts.TruncateLabel(field.GetValue(window) as string);
                if (text is null)
                    return;

                var kind = ContainsAnyIgnoreCase(field.Name, "search", "filter") ? "search" : "label";
                widgets.Add(new UiWidgetNode(
                    Kind: kind,
                    Name: field.Name,
                    Text: text));
            }
        }
        catch
        {
        }
    }

    private static bool ContainsAnyIgnoreCase(string value, params string[] terms)
    {
        for (var i = 0; i < terms.Length; i++)
        {
            if (value.Contains(terms[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsZeroRect(Rect rect) =>
        rect.x == 0f && rect.y == 0f && rect.width == 0f && rect.height == 0f;

    private static UiRect ToUiRect(Rect rect) =>
        new(
            float.IsFinite(rect.x) ? Round1(rect.x) : rect.x,
            float.IsFinite(rect.y) ? Round1(rect.y) : rect.y,
            float.IsFinite(rect.width) ? Round1(rect.width) : rect.width,
            float.IsFinite(rect.height) ? Round1(rect.height) : rect.height);

    private static double Round1(float value) =>
        float.IsFinite(value) ? Math.Round(value, 1, MidpointRounding.AwayFromZero) : 0.0;
}
