using System.Text.RegularExpressions;

namespace Subcore.Core.Logs;

/// <summary>Cuts an entry down to what is needed to start fixing it: what happened, and where in the mod.</summary>
internal static partial class LogShortener
{
    /// <summary>Stands where text was cut. <see cref="LogItem.Message"/> puts the item's number in it.</summary>
    public const string Cut = "\0";

    private const int MaxText = 400;

    // The end of a long message often says what was wrong, so some of it stays.
    private const int MaxTail = 80;
    private const int MaxModFrames = 4;
    private const int MaxGameFrames = 3;

    /// <summary>The message on one line: what was logged, and the innermost exception.</summary>
    public static string Message(LogEntry entry)
    {
        var lines = entry.Message.Split('\n').Select(line => Shorten(line.Trim())).Where(line => line is not ("" or "=== CRASH ===")).ToList();
        if (lines.Count == 0)
            return "(empty message)";
        if (entry.Category == HarmonyLog.Category)
            return Cap(Refusal(lines));

        var inner = lines.FindAll(line => line.StartsWith("---> ", StringComparison.Ordinal));
        return inner.Count == 0
            ? Cap(string.Join(" / ", lines))
            : $"{Cap(lines[0])} {(inner.Count > 1 ? "... " : "")}{Cap(inner[^1])}";
    }

    /// <summary>
    /// The code to look at, innermost first, or null when the stack does not help. These are the mod's
    /// own frames and the one they called into. The game's frames in between are left out.
    /// </summary>
    public static string? Stack(LogEntry entry)
    {
        var patches = entry.Frames.Where(IsPatch).Select(Patch).ToList();
        var thrown = entry.Frames.Where(frame => !IsPatch(frame) && !IsLogCall(frame)).ToList();
        var logCall = Callers(entry).ToList();

        var first = thrown.FindIndex(frame => frame.Kind == LogFrameKind.Mod);
        if (first >= 0)
        {
            var frames = new List<string>();
            if (first > 0)
            {
                // Where it went wrong, and what the mod called to get there.
                if (first > 1 && thrown[0].Kind == LogFrameKind.Game)
                    frames.Add(Name(thrown[0]) + (first > 2 ? " < ..." : ""));
                frames.Add(Name(thrown[first - 1]));
            }

            frames.AddRange(ModFrames(thrown));
            return $"at {string.Join(" < ", frames)}";
        }

        var parts = new List<string>();
        var isXml = thrown.Any(frame => XmlLoader().IsMatch(frame.Text));
        if (patches.FirstOrDefault(patch => patch.Mod is not null).Target is { } target)
        {
            var where = thrown.Find(frame => frame.Kind == LogFrameKind.Game) is { } top && Name(top) != target ? $"{Name(top)} < ... < " : "";
            var by = patches.Where(patch => patch.Target == target).Take(MaxModFrames).Select(patch => $"{patch.Kind} {patch.Method}");
            parts.Add($"at {where}{target}, patched by {string.Join(", ", by)}");
        }
        else if (!isXml && GameFrames(thrown) is { Count: > 0 } game)
        {
            // Nothing names a mod, so the frames are the only lead.
            parts.Add($"at {string.Join(" < ", game)}");
        }

        if (ModFrames(logCall) is { Count: > 0 } callers)
            parts.Add($"logged by {string.Join(" < ", callers)}");
        else if (parts.Count == 0 && entry.Mods.Count == 0 && GameFrames(logCall) is { Count: > 0 } frames)
            parts.Add($"logged by {string.Join(" < ", frames)}");
        return parts.Count == 0 ? null : string.Join(", ", parts);

        List<string> ModFrames(List<LogFrame> frames) =>
            [.. frames.Where(frame => frame.Kind == LogFrameKind.Mod).Select(Described).Distinct().Take(MaxModFrames)];

        static List<string> GameFrames(List<LogFrame> frames) =>
            [.. frames.Where(frame => frame.Kind == LogFrameKind.Game).Select(Name).Distinct().Take(MaxGameFrames)];

        string Described(LogFrame frame)
        {
            var patch = patches.Find(patch => patch.Method == Name(frame));
            return patch.Target is null ? Name(frame) : $"{Name(frame)} ({patch.Kind} on {patch.Target})";
        }
    }

    /// <summary>
    /// An error of the engine that only looks like one of the game. Windowless runs always have
    /// some, and no mod can do anything about them.
    /// </summary>
    public static bool IsEngineNoise(LogEntry entry) =>
        entry.Mods.Count == 0 && !entry.IsRootCause
        && (entry.IsEngine
            || entry.Message.Contains("Resolution too small (0x0)", StringComparison.Ordinal)
            || (Callers(entry).FirstOrDefault() is { Kind: LogFrameKind.Engine } caller
                && !caller.Text.StartsWith("System.", StringComparison.Ordinal)));

    /// <summary>Whether the entry is about an exception, and not just a text that someone logged.</summary>
    public static bool HasException(LogEntry entry) => entry.Frames.Any(frame => !IsPatch(frame) && !IsLogCall(frame));

    /// <summary>The call stack of the log call, without the logging code itself.</summary>
    private static IEnumerable<LogFrame> Callers(LogEntry entry) =>
        entry.Frames.Where(IsLogCall).SkipWhile(frame => LogMethod().IsMatch(frame.Text));

    private static bool IsPatch(LogFrame frame) =>
        frame.Kind == LogFrameKind.Harmony && frame.Text.Contains(" <- ", StringComparison.Ordinal);

    private static bool IsLogCall(LogFrame frame) => LogCall().IsMatch(frame.Text);

    /// <summary>Reads <c>PREFIX some.mod: Verse.Pawn.Tick &lt;- Void SomeMod.Patch:Prefix()</c>.</summary>
    private static (string Kind, string Target, string Method, string? Mod) Patch(LogFrame frame)
    {
        var sides = frame.Text.Split(" <- ", 2);
        var kind = sides[0].Replace("INNER ", "").Split(' ')[0].ToLowerInvariant();
        var method = sides[1].Split('(')[0];
        return (kind, sides[0][(sides[0].IndexOf(": ", StringComparison.Ordinal) + 2)..],
            method[(method.LastIndexOf(' ') + 1)..].Replace(':', '.'), frame.Mod);
    }

    /// <summary>The method, and the source line when the log has it.</summary>
    private static string Name(LogFrame frame)
    {
        var name = frame.Text.Split('(')[0];
        name = Lambda().Replace(name, ".$1 lambda").Replace("InvokeMessageMethod_", "");
        name = Iterator().Replace(name, ".$1").TrimStart('.');
        return SourceLine().Match(frame.Text) is { Success: true } source ? $"{name} ({source.Groups[1]}:{source.Groups[2]})" : name;
    }

    /// <summary>The blocks of Harmony's own log start with who, what and where, each on its own line.</summary>
    private static string Refusal(List<string> lines)
    {
        var error = lines.FindLast(line => !HarmonyLabel().IsMatch(line)) ?? lines[0];
        var original = Value("Original: ");
        return $"Harmony refused the patch {Value("Patch class: ")}{(original is null or "NULL" ? "" : $" on {original}")}: {error}";

        string? Value(string label) =>
            lines.Find(line => line.StartsWith(label, StringComparison.Ordinal))?[label.Length..];
    }

    private static string Shorten(string line)
    {
        // A whole def can follow. Its name is enough to find it.
        var context = Context().Match(line);
        if (context.Success && DefName().Match(line, context.Index) is { Success: true } name)
            line = $"{line[..context.Index]}<{context.Groups[1]} {name.Groups[1]}>";
        return ModPath().Replace(line, "");
    }

    private static string Cap(string text) => text.Length <= MaxText
        ? text
        : $"{text[..(MaxText - MaxTail)].TrimEnd()} {Cut} {text[^MaxTail..].TrimStart()}";

    [GeneratedRegex(@"\) \[0x[0-9A-F]+\]")]
    private static partial Regex LogCall();

    [GeneratedRegex(@"^(?:Verse\.Log|UnityEngine\.Debug)\.")]
    private static partial Regex LogMethod();

    [GeneratedRegex(@"^Verse\.(?:DirectXml|LoadableXml|XmlInheritance|XmlToObject)")]
    private static partial Regex XmlLoader();

    [GeneratedRegex(@"[.+]<>c(?:__\w+)?(?:`\d+)?[.+]<([^>]+)>b__\w+")]
    private static partial Regex Lambda();

    [GeneratedRegex(@"[.+]<(\w+)>d__\w+(?:`\d+)?\.MoveNext")]
    private static partial Regex Iterator();

    [GeneratedRegex(@" in (?:.*[/\\])?([^/\\]+\.\w+):(?:line )?(\d+)$")]
    private static partial Regex SourceLine();

    [GeneratedRegex(@"^(?:Exception from user |Original: |Patch class: |Patch: )")]
    private static partial Regex HarmonyLabel();

    [GeneratedRegex(@"(?<=(?:Context|[Nn]ode): )<([\w.]+)[^>]*>.*$")]
    private static partial Regex Context();

    [GeneratedRegex(@"<defName>\s*([^<\s]+)")]
    private static partial Regex DefName();

    // What comes before "Mods/SomeMod/...", or before the Workshop's "294100/123/...".
    [GeneratedRegex(@"(?<![\w.])~?/[^\n""'<>:]*?/(?=(?:Mods|294100)/[^/\n]+/)")]
    private static partial Regex ModPath();
}
