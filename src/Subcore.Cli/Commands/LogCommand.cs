using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;
using Subcore.Core.Logs;

namespace Subcore.Cli.Commands;

internal static class LogCommand
{
    private static readonly JsonSerializerOptions SnakeCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly Option<string?> Mod =
        new("--mod") { Description = "Only show this mod. Takes a package id or a name.", HelpName = "name" };

    private static readonly Option<int?> Full =
        new("--full") { Description = "Show one item complete, with the whole stack. Takes the number in front of it.", HelpName = "number" };

    private static readonly Option<bool> Follow =
        ModCommands.Flag("--follow", "Show new problems while the game runs, and end when it ends.");

    private static readonly Option<bool> All =
        ModCommands.Flag("--all", "Show everything the game and the mods logged, without a limit. Engine messages are only counted.");

    private static readonly Option<string?> Profile =
        new("--profile") { Description = "The profile to look in. Default: the one with the newest run.", HelpName = "name" };

    private static readonly Option<string?> Since =
        new("--since") { Description = "Only show entries added after a cursor returned by a previous log read.", HelpName = "cursor" };

    public static Command Create()
    {
        var command = new Command("log", "Show the errors and warnings of the last test game, grouped by mod.") { Mod, Full, Follow, All, Profile, Since };
        command.Validators.Add(result =>
        {
            if (result.GetValue(Follow) && result.GetResult(Full) is not null)
                result.AddError("--full shows one item, so it cannot be combined with --follow.");
            if (result.GetValue(Follow) && result.GetResult(Since) is not null)
                result.AddError("--since reads a delta snapshot, so it cannot be combined with --follow.");
            if (result.GetResult(Full) is not null && result.GetResult(Since) is not null)
                result.AddError("--full shows one item, so it cannot be combined with --since.");
        });
        command.SetAction(args =>
        {
            var log = RunLog.OpenNewest(HostEnvironment.Current, args.GetValue(Profile));
            var mod = args.GetValue(Mod) is { } name ? log.FindMod(name) : null;
            var all = args.GetValue(All);
            if (args.GetValue(Follow))
                return ShowLive(args, log, mod, all);

            var since = args.GetValue(Since);
            var summary = string.IsNullOrWhiteSpace(since) ? log.Read() : log.Read(since);
            return args.GetValue(Full) is { } number
                ? ShowItem(args, summary, summary.Find(number))
                : Reporter.For(args).Finish(summary.ToText(mod, all), Details(summary, mod, all), ExitCode(summary));
        });
        return command;
    }

    public static int ExitCode(LogSummary summary) => summary.Failed ? ExitCodes.LogErrors : ExitCodes.Success;

    public static object Details(LogSummary summary, string? mod = null, bool all = false)
    {
        var (shown, leftOut) = summary.Select(mod, all);
        var obj = new JsonObject
        {
            ["tested_mod"] = summary.Run.Mod,
            ["state"] = Name(summary.State),
            ["started"] = JsonSerializer.SerializeToNode(summary.Started, SnakeCaseJson),
            ["counts"] = JsonSerializer.SerializeToNode(new { summary.TestedMod, summary.OtherMods, summary.UnknownMod }, SnakeCaseJson),
            ["items"] = JsonSerializer.SerializeToNode(shown.Select(Item), SnakeCaseJson),
            ["left_out"] = leftOut.Count,
            ["engine"] = JsonSerializer.SerializeToNode(summary.Engine, SnakeCaseJson),
            ["cursor"] = summary.Cursor,
        };
        if (summary.NewEntriesOnly)
            obj["new_entries_only"] = true;
        if (summary.CursorReset)
            obj["cursor_reset"] = true;
        return obj;
    }

    private static int ShowLive(ParseResult args, RunLog log, string? mod, bool all)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            foreach (var item in log.Follow(stop.Token))
            {
                if ((all || item.IsProblem) && (mod is null || mod.Equals(item.Mod, StringComparison.OrdinalIgnoreCase)))
                    Reporter.For(args).Finish(LogSummary.Line(item, showMod: true), new { Item = Item(item) });
            }
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }

        var summary = log.Read();
        return Reporter.For(args).Finish(summary.Headline, Details(summary, mod, all), ExitCode(summary));
    }

    private static int ShowItem(ParseResult args, LogSummary summary, LogItem item)
    {
        var entry = item.Entry;
        var details = new
        {
            Item = new
            {
                item.Number,
                item.Count,
                Severity = Name(entry.Severity),
                RootCause = entry.IsRootCause,
                entry.Mods,
                entry.Time,
                entry.Source,
                entry.Line,
                entry.Message,
                Stack = entry.Frames.Select(frame => frame.Text),
                Similar = item.Variants,
            },
        };
        return Reporter.For(args).Finish(item.ToFullText(), details, ExitCode(summary));
    }

    private static object Item(LogItem item) => new
    {
        item.Number,
        item.Count,
        Severity = Name(item.Entry.Severity),
        RootCause = item.Entry.IsRootCause,
        item.Mod,
        item.Message,
        item.Stack,
    };

    private static string Name(Enum value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}
