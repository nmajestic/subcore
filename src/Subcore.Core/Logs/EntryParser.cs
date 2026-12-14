using System.Text.RegularExpressions;

namespace Subcore.Core.Logs;

/// <summary>An entry as it is in the file. The first line has its timestamp, level and category removed.</summary>
internal sealed record RawEntry(DateTimeOffset Time, int Line, LogSeverity Severity, string? Category, List<string> Lines);

/// <summary>Splits an entry into its message and stack, and ranks the mods it may come from.</summary>
internal sealed partial class EntryParser(ModIndex mods, string source)
{
    public LogEntry Parse(RawEntry raw)
    {
        var message = new List<string> { raw.Lines[0] };
        var thrown = new List<LogFrame>();
        var logCall = new List<LogFrame>();
        var patches = new List<(LogFrame Frame, string Target)>();
        foreach (var line in raw.Lines.Skip(1))
        {
            // Messages are written raw, so a line only counts as a frame when all of it looks like one.
            if (StackFrame().Match(line) is { Success: true } frame)
                (frame.Groups[1].Length == 3 ? thrown : logCall).Add(Frame(frame.Groups[2].Value));
            else if (PatchLine().Match(line) is { Success: true } patch)
                patches.Add((Patch(line.Trim(' ', '-'), patch), patch.Groups["target"].Value));
            else if (!StackNoise().IsMatch(line))
                message.Add(line);
        }

        var text = string.Join('\n', message).TrimEnd();
        var isReset = text.Contains("Resetting mods config and trying again", StringComparison.Ordinal);
        var ranked = Rank(raw, text, thrown, logCall, patches);
        return new LogEntry(
            raw.Time,
            raw.Line,
            // The game calls this a warning, but it has just turned every mod off.
            isReset && raw.Severity < LogSeverity.Error ? LogSeverity.Error : raw.Severity,
            raw.Category,
            LogScrubber.Scrub(text),
            [.. thrown.Select(Finish), .. patches.Select(patch => Finish(patch.Frame)), .. logCall.Select(Finish)],
            ranked)
        {
            Source = source,
            RawMessage = text,
            IsRootCause = isReset || raw.Category == "Crash"
                || text.StartsWith("Reached max messages limit", StringComparison.Ordinal),
        };

        LogFrame Finish(LogFrame frame)
        {
            var mod = frame.Mod;
            if (frame.Kind == LogFrameKind.Game && patches.Count > 0)
                mod = patches.FirstOrDefault(patch => patch.Frame.Mod is not null && patch.Target == Method(frame.Text)).Frame?.Mod;
            return new LogFrame(LogScrubber.Scrub(frame.Text), frame.Kind, mod);
        }
    }

    /// <summary>The strongest evidence first. See "Finding the responsible mod" in the research doc.</summary>
    private List<string> Rank(
        RawEntry raw, string text, List<LogFrame> thrown, List<LogFrame> logCall, List<(LogFrame Frame, string Target)> patches)
    {
        // Other levels mention mods without blaming them, such as the list of active mods.
        var isProblem = raw.Severity >= LogSeverity.Warning && !LogEntry.IsEngineCategory(raw.Category);
        var ranked = new List<string>();
        Add(thrown.Where(frame => frame.Kind == LogFrameKind.Mod).Select(frame => frame.Mod));
        if (isProblem)
            Add(mods.Stated(text));
        Add(logCall.Where(frame => frame.Kind == LogFrameKind.Mod).Select(frame => frame.Mod));
        // Patches on the method closest to the error first.
        var methods = patches.Count == 0 ? [] : thrown.Select(frame => Method(frame.Text)).ToList();
        Add(patches.OrderBy(patch => (uint)methods.IndexOf(patch.Target)).Select(patch => patch.Frame.Mod));
        if (isProblem)
            Add(mods.Named(text));
        return ranked;

        void Add(IEnumerable<string?> found) => ranked.AddRange(
            found.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(mod => !ranked.Contains(mod, StringComparer.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>Tells what a frame belongs to, from its assembly if it names one, else from its type.</summary>
    public LogFrame Frame(string text)
    {
        // The engine's message calls, such as InvokeMessageMethod_SomeMod.Runner.Update.
        var method = Method(text);
        if (method.StartsWith("InvokeStub_", StringComparison.Ordinal))
            return new LogFrame(text, LogFrameKind.Engine, null);

        var type = method.LastIndexOf('.') is > 0 and var dot ? method[..dot].TrimEnd('.') : "";
        var kind = CodeNames.KindOf(type);
        string? mod;
        if (FrameAssembly().Match(text) is { Success: true } match)
        {
            var assembly = match.Groups[1].Value;
            if (assembly == CodeNames.GameAssembly)
                return new LogFrame(text, LogFrameKind.Game, null);
            if (CodeNames.IsShared(assembly))
                return new LogFrame(text, CodeNames.KindOf(assembly), null);
            mod = mods.OwnerOfAssembly(assembly);
            // A mod can declare types in the game's namespaces.
            if (kind == LogFrameKind.Game)
                kind = LogFrameKind.Mod;
        }
        else
        {
            mod = CodeNames.IsShared(type) ? null : mods.OwnerOfCode(type);
        }

        return new LogFrame(text, mod is null ? kind : LogFrameKind.Mod, mod);
    }

    private LogFrame Patch(string text, Match line)
    {
        // "Void SomeMod.SomePatch:Prefix(...)"
        var method = line.Groups["patch"].Value.Split('(')[0];
        var type = method[(method.LastIndexOf(' ') + 1)..].Split(':')[0];
        var mod = CodeNames.IsShared(type)
            ? null
            : mods.OwnerOfCode(type) ?? mods.WithId(line.Groups["id"].Value);
        return new LogFrame(text, LogFrameKind.Harmony, mod);
    }

    /// <summary>Type and method name, without arguments or the prefix of generated call methods.</summary>
    private static string Method(string frame)
    {
        var name = frame.Split('(', 2)[0];
        const string prefix = "InvokeMessageMethod_";
        var start = name.IndexOf(prefix, StringComparison.Ordinal);
        return start < 0 ? name : name[(start + prefix.Length)..];
    }

    // Exceptions indent their frames by 3 spaces, log calls by 4.
    [GeneratedRegex(@"^( {3,4})at (\S.*\(.*\).*)$")]
    private static partial Regex StackFrame();

    [GeneratedRegex(@"^    - (?:INNER )?(?:PREFIX|POSTFIX|TRANSPILER|FINALIZER) (?<id>.+?): (?<target>\S.*) <- (?<patch>.+:.+\(.*)$")]
    private static partial Regex PatchLine();

    [GeneratedRegex(@"^(?:\[Ref [0-9A-F]{8}\].*|\s*--- End of (?:inner exception )?stack trace.*---)$")]
    private static partial Regex StackNoise();

    // "in SomeMod.dll:token 0x6000012+0x4", "in 0Harmony:token 0x...", or just "in SomeMod.dll".
    [GeneratedRegex(@"\) in ([^/\\:]+?)(?:\.dll)?(?::token 0x\S*|(?<=\.dll))$")]
    private static partial Regex FrameAssembly();
}
