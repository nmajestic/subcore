using System.Text.Json;

namespace Subcore.Link;

public sealed record LinkGridPoint(int X, int Z);

public sealed record DefLabelSummary(string DefName, string? Label);

public sealed record CappedListResult<T>(
    int Total,
    int LeftOut,
    IReadOnlyList<T> Items);

public sealed record LinkStatusResult(
    string ProgramState,
    int? TicksGame,
    bool HasMap,
    int ActiveModCount,
    int FrameCount,
    int RegisteredMethodCount,
    double UptimeSeconds);

public static class LinkJsonParams
{
    public static bool HasProperty(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } obj
        && obj.TryGetProperty(name, out _);

    public static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return null;

        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    public static int GetInt(JsonElement? parameters, string name, int defaultValue = 0) =>
        TryGetInt(parameters, name, out var value) ? value : defaultValue;

    public static bool TryGetInt(JsonElement? parameters, string name, out int value)
    {
        value = 0;
        if (parameters is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        return prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value);
    }

    public static double GetDouble(JsonElement? parameters, string name, double defaultValue = 0) =>
        TryGetDouble(parameters, name, out var value) ? value : defaultValue;

    public static bool TryGetDouble(JsonElement? parameters, string name, out double value)
    {
        value = 0;
        if (parameters is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        return prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value);
    }

    public static float? TryGetOptionalFloat(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return null;

        if (obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetSingle(out var value))
        {
            return value;
        }

        return null;
    }

    public static bool GetBool(JsonElement? parameters, string name, bool defaultValue = false) =>
        TryGetBool(parameters, name, out var value) ? value : defaultValue;

    public static bool TryGetBool(JsonElement? parameters, string name, out bool value)
    {
        value = false;
        if (parameters is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }

        return false;
    }

    public static bool TryGetStringOrInt(
        JsonElement? parameters,
        string name,
        out string? stringValue,
        out int? intValue)
    {
        stringValue = null;
        intValue = null;

        if (parameters is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var num))
        {
            intValue = num;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            var text = prop.GetString();
            if (string.IsNullOrWhiteSpace(text))
                return false;

            if (int.TryParse(text, out var parsedNum))
                intValue = parsedNum;
            stringValue = text;
            return true;
        }

        return false;
    }

    public static IReadOnlyList<string> ReadStringArray(JsonElement? parameters, params string[] propertyNames)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return [];

        foreach (var propertyName in propertyNames)
        {
            if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
                continue;

            var items = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = item.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        items.Add(value);
                }
            }

            return items;
        }

        return [];
    }

    public static int[] ReadIntArray(JsonElement? parameters, string propertyName)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return [];

        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<int>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var token))
                list.Add(token);
        }

        return [.. list];
    }

    public static CappedListResult<TOut> CapList<TIn, TOut>(
        IEnumerable<TIn> source,
        int limit,
        Func<TIn, TOut> selector)
    {
        var total = 0;
        var items = new List<TOut>(Math.Max(0, limit));

        foreach (var item in source)
        {
            total++;
            if (items.Count < limit)
                items.Add(selector(item));
        }

        return new CappedListResult<TOut>(
            Total: total,
            LeftOut: Math.Max(0, total - items.Count),
            Items: items);
    }
}
