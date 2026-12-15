using System.Text.RegularExpressions;

namespace Subcore.Core.Logs;

public sealed class LogItem
{
    private const int MaxVariants = 10;

    private readonly string _message;
    private readonly List<string> _variants = [];

    internal LogItem(LogEntry entry)
    {
        Entry = entry;
        _message = LogShortener.Message(entry);
        Stack = LogShortener.Stack(entry);
    }

    public int Number { get; internal set; }

    public int Count { get; private set; } = 1;

    public LogEntry Entry { get; }

    public string? Mod => Entry.Mods.Count == 0 ? null : Entry.Mods[0];

    public bool IsProblem => Entry.IsRootCause || Entry.Severity >= LogSeverity.Warning;

    public bool IsError => Entry.IsRootCause || Entry.Severity >= LogSeverity.Error;

    public string Message => _message.Replace(LogShortener.Cut, $"[cut, see --full {Number}]");

    public string? Stack { get; }

    public IReadOnlyList<string> Variants => _variants;

    public string ToFullText()
    {
        var source = $"{Entry.Source}{(Entry.Line == 0 ? "" : $" line {Entry.Line}")}";
        var mods = Entry.Mods.Count switch
        {
            0 => "mod unknown",
            1 => Entry.Mods[0],
            _ => $"{Entry.Mods[0]} (or {string.Join(", ", Entry.Mods.Skip(1))})",
        };
        List<string> lines =
        [
            $"[{Number}] {(Entry.IsRootCause ? "root cause" : Entry.Severity.ToString().ToLowerInvariant())}, {mods}, "
            + $"{(Count == 1 ? "once" : $"{Count} times, first")} at {Entry.Time:HH:mm:ss}, {source}",
            "",
            Entry.Message.Trim(),
            .. Entry.Frames.Select(frame => $"    {frame.Text}"),
        ];
        if (_variants.Count > 0)
            lines.AddRange(["", "Counted as the same:", .. _variants.Select(text => $"  {text.Trim().Split('\n')[0]}")]);
        return string.Join('\n', lines);
    }

    internal void Add(LogEntry entry)
    {
        Count++;
        if (_variants.Count < MaxVariants && entry.Message != Entry.Message && !_variants.Contains(entry.Message))
            _variants.Add(entry.Message);
    }
}

internal sealed partial class LogItems
{
    private readonly Dictionary<(string?, LogSeverity, string?, string), LogItem> _byKey = [];
    private readonly List<LogItem> _problems = [];
    private readonly List<LogItem> _others = [];
    private readonly SortedDictionary<string, int> _engine = new(StringComparer.Ordinal);

    public IReadOnlyList<LogItem> Problems => _problems;

    public IReadOnlyDictionary<string, int> Engine => _engine;

    public LogItem? Add(LogEntry entry)
    {
        var item = AddOrMerge(entry, out var isNew);
        return isNew ? item : null;
    }

    public LogItem? AddOrMerge(LogEntry entry, out bool isNew)
    {
        if (LogShortener.IsEngineNoise(entry))
        {
            var logger = entry.IsEngine ? entry.Category! : "other";
            _engine[logger] = _engine.GetValueOrDefault(logger) + 1;
            isNew = false;
            return null;
        }

        var item = new LogItem(entry);
        var key = (item.Mod, entry.Severity, item.Stack, Pattern(entry));
        if (_byKey.TryGetValue(key, out var same))
        {
            same.Add(entry);
            isNew = false;
            return same;
        }

        _byKey.Add(key, item);
        (item.IsProblem ? _problems : _others).Add(item);
        if (item.IsProblem)
            item.Number = _problems.Count;
        isNew = true;
        return item;
    }

    public IReadOnlyList<LogItem> All()
    {
        for (var i = 0; i < _others.Count; i++)
            _others[i].Number = _problems.Count + i + 1;
        return [.. _problems, .. _others];
    }

    private static string Pattern(LogEntry entry)
    {
        var text = entry.Message;
        // When the mod's own code threw, what the game was doing it to does not matter. "Exception
        // ticking Ann" and "Exception ticking Bob" are one bug. File and def names still count.
        if (Thrown().Match(text) is { Success: true } thrown && entry.Frames.Any(frame => frame.Kind == LogFrameKind.Mod))
            text = PlainName().Replace(text[..thrown.Index], "*") + text[thrown.Index..];
        return Number().Replace(ThingId().Replace(text, "$1#"), "#");
    }

    [GeneratedRegex(@"\b(?:\w+\.)+\w*Exception\b")]
    private static partial Regex Thrown();

    // "Ann" or "Old Ann", but not SomeDef, Some.Type or Some_Thing.
    [GeneratedRegex(@"(?<=\w )(?<![\w.'""/])[A-Z][a-z]+(?:[ '-][A-Z][a-z]+)*(?![\w.'""/])")]
    private static partial Regex PlainName();

    // The game numbers everything it makes, as in Human1234. Short numbers are often part of a def's name.
    [GeneratedRegex(@"\b(Thing_[A-Za-z_]+|[A-Za-z_]*[A-Za-z])(?:(?<=Thing_[A-Za-z_]+)\d+|\d{3,})\b")]
    private static partial Regex ThingId();

    // Not in a path, a quote or XML, where another number means another problem. Nor is "line 12".
    [GeneratedRegex(@"0x[0-9A-Fa-f]+|(?<![\w/""'.<>=-]|\b[Ll]ine )-?\d+(?:[.,]\d+)*(?![\w/""'<>]|\.\w)")]
    private static partial Regex Number();
}
