using System.Text.Json;
using Subcore.Core.Build;
using Subcore.Core.Launch;
using Subcore.Core.Logs;
using Subcore.Core.Mods;

namespace Subcore.Mcp;

internal static class McpFormat
{
    public static object? Mod(ModRepo? mod) =>
        mod is null ? null : new { mod.PackageId, mod.Version, Path = mod.Root };

    public static object[] Steps(IReadOnlyList<(StepResult Result, double Seconds)> steps) =>
        steps.Select(step => new
        {
            step.Result.Name,
            Status = step.Result.Status.ToString().ToLowerInvariant(),
            step.Result.Detail,
            step.Result.Output,
            step.Result.Warnings,
            step.Seconds,
        })
        .ToArray();

    public static object Launch(
        ModRepo mod,
        string profile,
        IReadOnlyList<string> warnings,
        LaunchedGame? game,
        Exception? failure)
    {
        var launchFailure = failure as LaunchException;
        return new
        {
            Mod = Mod(mod),
            Profile = profile,
            game?.Pid,
            game?.LoadSeconds,
            Log = launchFailure?.Log ?? game?.Profile.PlayerLog,
            launchFailure?.CrashReport,
            game?.ActiveMods,
            Warnings = warnings,
        };
    }

    public static object LogSummaryObject(LogSummary summary, string? mod = null, bool all = false)
    {
        var (shown, leftOut) = summary.Select(mod, all);
        return new
        {
            TestedMod = summary.Run.Mod,
            State = Snake(summary.State),
            summary.Started,
            Counts = new { summary.TestedMod, summary.OtherMods, summary.UnknownMod },
            Items = shown.Select(LogItemSummary).ToArray(),
            LeftOut = leftOut.Count,
            summary.Engine,
        };
    }

    public static object LogItemFull(LogItem item)
    {
        var entry = item.Entry;
        return new
        {
            item.Number,
            item.Count,
            Severity = Snake(entry.Severity),
            RootCause = entry.IsRootCause,
            entry.Mods,
            entry.Time,
            entry.Source,
            entry.Line,
            entry.Message,
            Stack = entry.Frames.Select(frame => frame.Text).ToArray(),
            Similar = item.Variants,
        };
    }

    public static object[] StopGames(IReadOnlyList<(string Profile, StopResult Result)> stopped) =>
        stopped.Select(game => new
        {
            game.Profile,
            Outcome = Snake(game.Result.Outcome),
            game.Result.CrashReport,
            game.Result.CrashKilled,
        })
        .ToArray();

    private static object LogItemSummary(LogItem item) => new
    {
        item.Number,
        item.Count,
        Severity = Snake(item.Entry.Severity),
        RootCause = item.Entry.IsRootCause,
        item.Mod,
        item.Message,
        item.Stack,
    };

    private static string Snake(Enum value) =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}
