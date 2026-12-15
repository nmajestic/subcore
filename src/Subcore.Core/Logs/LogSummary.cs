using System.Globalization;
using Subcore.Core.Launch;

namespace Subcore.Core.Logs;

/// <summary>What went wrong in a run, grouped by mod.</summary>
/// <param name="Run">The mod under test and the active mods.</param>
/// <param name="Started">When the game started. Null when it has no log yet.</param>
/// <param name="Items">Everything that was logged, by number. Not only problems.</param>
/// <param name="Engine">How many messages the engine itself logged, by logger. They are not in <paramref name="Items"/>.</param>
/// <param name="Cursor">Opaque incremental read cursor for subsequent <c>since</c> queries.</param>
/// <param name="NewEntriesOnly">True when this summary contains only entries added after the supplied cursor.</param>
/// <param name="CursorReset">True when the supplied cursor did not match the current run and fell back to a full summary.</param>
public sealed record LogSummary(
    TestRun Run,
    RunState State,
    DateTimeOffset? Started,
    IReadOnlyList<LogItem> Items,
    IReadOnlyDictionary<string, int> Engine,
    string? Cursor = null,
    bool NewEntriesOnly = false,
    bool CursorReset = false)
{
    // What fits on one screen. Lines that are longer than the screen is wide count for more.
    private const int MaxRows = 50;
    private const int RowWidth = 120;

    // Of one kind of problem, show this many before the other kinds.
    private const int MaxOfAKind = 3;

    private const int MaxModsLeftOut = 5;

    /// <summary>Whether the mod under test has errors, or the run went wrong as a whole, such as in a crash.</summary>
    public bool Failed => State == RunState.Crashed
        || Items.Any(item => item.Entry.IsRootCause || (item.IsError && IsMod(item, Run.Mod)));

    /// <summary>The problems of the mod under test.</summary>
    public ProblemCount TestedMod => Count(item => IsMod(item, Run.Mod));

    public ProblemCount OtherMods => Count(item => item.Mod is not null && !IsMod(item, Run.Mod));

    /// <summary>Problems that nothing connects to a mod.</summary>
    public ProblemCount UnknownMod => Count(item => item.Mod is null);

    /// <summary>The first line: how many problems there are, whose they are, and how the game ended.</summary>
    public string Headline
    {
        get
        {
            List<string> counts = [$"{Run.Mod}: {TestedMod}"];
            if (OtherMods.Any)
                counts.Add($"other mods: {OtherMods}");
            if (UnknownMod.Any)
                counts.Add($"mod unknown: {UnknownMod}");

            var state = State switch
            {
                RunState.Starting => "is still starting and has no log yet",
                RunState.Running => "is still running",
                RunState.ClosedCleanly => "closed cleanly",
                RunState.Crashed => "CRASHED",
                // Nobody can tell whether it died or was killed, for example by Subcore after a timeout.
                _ => "did not close normally, and left no crash report",
            };
            var started = Started is { } time ? $" (started {time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)})" : "";
            return $"{string.Join("; ", counts)}. The game{started} {state}.";
        }
    }

    /// <exception cref="SubcoreException">There is no item with that number.</exception>
    public LogItem Find(int number) => Items.FirstOrDefault(item => item.Number == number)
        ?? throw new SubcoreException($"There is no item {number} in this run. {(Items.Count == 0 ? "It has none." : $"The last one is {Items.Count}.")}");

    /// <summary>The items to show, most important first, and the ones that did not fit on the screen.</summary>
    /// <param name="mod">Only this mod's items. Null for every mod.</param>
    /// <param name="all">Everything that was logged, and no limit. Otherwise only errors and warnings.</param>
    public (IReadOnlyList<LogItem> Shown, IReadOnlyList<LogItem> LeftOut) Select(string? mod = null, bool all = false)
    {
        var items = Items.Where(item => (all || item.IsProblem) && (mod is null || IsMod(item, mod)))
            .OrderBy(Section).ThenBy(item => item.Mod, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Number)
            .ToList();
        if (all)
            return (items, []);

        // Warnings about an exception are often the only place that says what is wrong.
        var byImportance = items.GroupBy(item => (Section(item), item.Mod, Kind(item)))
            .SelectMany(kind => kind.Select((item, index) => (Item: item, Extra: index >= MaxOfAKind)))
            .OrderBy(item => Section(item.Item))
            .ThenBy(item => !item.Item.IsError && !LogShortener.HasException(item.Item.Entry))
            .ThenBy(item => item.Extra)
            .ThenBy(item => item.Item.Number);
        var rows = MaxRows;
        // One that is too long does not let a later one go first, so nothing important is skipped.
        var shown = byImportance.TakeWhile(item => (rows -= Rows(item.Item)) >= 0).Select(item => item.Item).ToHashSet();
        return (items.FindAll(shown.Contains), items.FindAll(item => !shown.Contains(item)));
    }

    /// <summary>The summary as text, for one screen.</summary>
    /// <inheritdoc cref="Select"/>
    public string ToText(string? mod = null, bool all = false)
    {
        var (shown, leftOut) = Select(mod, all);
        List<string> lines = [Headline];
        foreach (var section in shown.GroupBy(item => (Section: Section(item), Mod: Section(item) == 0 ? null : item.Mod)))
        {
            lines.Add("");
            lines.Add(section.Key switch
            {
                { Section: 0 } => "Root cause, look here first:",
                { Mod: null } => "Mod unknown:",
                { Mod: var id } => $"{id}:",
            });
            lines.AddRange(section.Select(item => Line(item, showMod: section.Key.Section == 0)));
        }

        if (leftOut.Count > 0)
        {
            var mods = leftOut.GroupBy(item => item.Mod ?? "an unknown mod").Select(group => group.Count() <= MaxOfAKind
                ? $"[{string.Join("] [", group.Select(item => item.Number))}] from {group.Key}"
                : $"{group.Count()} from {group.Key}").ToList();
            var more = mods.Count > MaxModsLeftOut ? $", and {mods.Count - MaxModsLeftOut} more mods" : "";
            lines.Add("");
            lines.Add($"{leftOut.Count} left out: {string.Join(", ", mods.Take(MaxModsLeftOut))}{more}. "
                + "See them with --full <number>, --mod <id> or --all.");
        }

        if (all && mod is null && Engine.Count > 0)
        {
            lines.Add("");
            lines.Add($"Engine messages, only counted: {string.Join(", ", Engine.Select(logger => $"{logger.Key} {logger.Value}"))}");
        }

        return string.Join('\n', lines);
    }

    /// <summary>One item as text: its number, how often it came, the message, and the code to look at on a second line.</summary>
    /// <param name="showMod">Name the mod too, for an item that is not below its mod's name.</param>
    public static string Line(LogItem item, bool showMod = false)
    {
        var number = item.Number == 0 ? "" : $"[{item.Number}] ";
        var count = item.Count == 1 ? "" : $"{item.Count}x{(item.Variants.Count == 0 ? "" : " similar")} ";
        var severity = item.IsError ? "" : $"{item.Entry.Severity.ToString().ToLowerInvariant()}: ";
        var mod = showMod && item.Mod is not null ? $"{item.Mod}: " : "";
        // The stack of something that is no problem does not matter.
        return $"{number}{mod}{count}{severity}{item.Message}{(item.Stack is null || !item.IsProblem ? "" : $"\n    {item.Stack}")}";
    }

    private static int Rows(LogItem item) => Line(item).Split('\n').Sum(line => (line.Length + RowWidth - 1) / RowWidth);

    /// <summary>Root causes, the mod under test, other mods, and what no mod was found for.</summary>
    private int Section(LogItem item) =>
        item.Entry.IsRootCause ? 0 : IsMod(item, Run.Mod) ? 1 : item.Mod is not null ? 2 : 3;

    /// <summary>The plain words at the start, so one mistake that is in many defs is one kind.</summary>
    private static string Kind(LogItem item) =>
        string.Join(' ', item.Message.Split(' ').Where(word => word.All(char.IsLetter) && !word.Skip(1).Any(char.IsUpper)).Take(6));

    private static bool IsMod(LogItem item, string packageId) => item.Mod is { } mod && Same(mod, packageId);

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private ProblemCount Count(Func<LogItem, bool> which)
    {
        var items = Items.Where(item => item.IsProblem).Where(which).ToList();
        var errors = items.Count(item => item.IsError);
        return new ProblemCount(errors, items.Count - errors);
    }
}

/// <summary>How many different problems there are. One that came back many times counts once.</summary>
public sealed record ProblemCount(int Errors, int Warnings)
{
    internal bool Any => Errors + Warnings > 0;

    public override string ToString()
    {
        var parts = new[] { (Errors, "error"), (Warnings, "warning") }.Where(part => part.Item1 > 0)
            .Select(part => $"{part.Item1} {part.Item2}{(part.Item1 == 1 ? "" : "s")}").ToList();
        return parts.Count == 0 ? "no errors or warnings" : string.Join(", ", parts);
    }
}
