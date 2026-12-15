using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Saves;

namespace Subcore.Cli.Commands;

/// <summary><c>subcore save</c> commands for streaming <c>.rws</c> forensics and isolated save replay.</summary>
public static class SaveCommand
{
    public static Command Create()
    {
        var command = new Command("save", "Inspect RimWorld .rws save files and replay them in isolated profiles.");
        command.Subcommands.Add(CreateInspect());
        command.Subcommands.Add(CreateReplay());
        return command;
    }

    private static Command CreateInspect()
    {
        var fileArg = new Argument<string>("file") { Description = "Path to the RimWorld .rws save file." };
        var modOpt = new Option<string?>("--mod")
        {
            Description = "Filter issues to a single mod packageId.",
            HelpName = "packageId",
        };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum entries per issue list (default 25).",
            HelpName = "n",
            DefaultValueFactory = _ => SaveInspectOptions.DefaultLimit,
        };

        limitOpt.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var value) && value <= 0)
                result.AddError("--limit must be at least 1.");
        });

        var cmd = new Command("inspect", "Stream-parse a .rws save file and emit a compact (< 4 KB) forensic summary.")
        {
            fileArg,
            modOpt,
            limitOpt,
        };

        cmd.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            try
            {
                var file = Path.GetFullPath(args.GetValue(fileArg)!);
                var modFilter = args.GetValue(modOpt);
                var limit = args.GetValue(limitOpt);
                var gameDir = TryResolveGameDir(args);

                var report = SaveInspector.Inspect(
                    file,
                    new SaveInspectOptions
                    {
                        ModFilter = modFilter,
                        Limit = limit,
                        GameDir = gameDir,
                    });

                var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    SaveInspector.FormatReport(report),
                    BuildInspectPayload(report),
                    exitCode);
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                return reporter.Error(e.Message);
            }
        });

        return cmd;
    }

    private static Command CreateReplay()
    {
        var fileArg = new Argument<string>("file") { Description = "Path to the RimWorld .rws save file." };
        var profileOpt = new Option<string>("--profile")
        {
            Description = "Isolated test profile name (default: save-replay).",
            HelpName = "name",
            DefaultValueFactory = _ => SaveReplayOptions.DefaultProfile,
        };
        var ticksOpt = new Option<int>("--ticks")
        {
            Description = "Number of simulation ticks to advance via Subcore Link after load.",
            HelpName = "n",
            DefaultValueFactory = _ => 0,
        };
        var timeoutOpt = new Option<int>("--timeout")
        {
            Description = "Timeout in seconds waiting for the save to load and advance (default 180).",
            HelpName = "seconds",
            DefaultValueFactory = _ => 180,
        };
        var dryRunOpt = new Option<bool>("--dry-run")
        {
            Description = "Prepare the isolated profile and copy the save without launching RimWorld.",
        };

        ticksOpt.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var value) && value < 0)
                result.AddError("--ticks must be 0 or greater.");
        });
        timeoutOpt.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var value) && value <= 0)
                result.AddError("--timeout must be more than 0 seconds.");
        });

        var cmd = new Command("replay", "Replay a .rws save file inside an isolated Subcore test profile.")
        {
            fileArg,
            profileOpt,
            ticksOpt,
            timeoutOpt,
            dryRunOpt,
        };

        cmd.SetAction(async (args, ct) =>
        {
            var reporter = Reporter.For(args);
            try
            {
                var file = Path.GetFullPath(args.GetValue(fileArg)!);
                var profile = args.GetValue(profileOpt) ?? SaveReplayOptions.DefaultProfile;
                var ticks = args.GetValue(ticksOpt);
                var timeoutSeconds = args.GetValue(timeoutOpt);
                var dryRun = args.GetValue(dryRunOpt);
                var wantsJson = GlobalOptions.WantsJson(args);

                var paths = GlobalOptions.Paths(args);
                var service = new SaveReplayService(
                    HostEnvironment.Current,
                    paths,
                    warn: msg =>
                    {
                        if (!wantsJson)
                            Console.Error.WriteLine($"warning: {msg}");
                    });

                var report = await service.ReplayAsync(
                    file,
                    new SaveReplayOptions
                    {
                        Profile = profile,
                        Ticks = ticks,
                        Timeout = TimeSpan.FromSeconds(timeoutSeconds),
                        DryRun = dryRun,
                    },
                    ct).ConfigureAwait(false);

                var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    SaveReplayService.FormatReport(report),
                    BuildReplayPayload(report),
                    exitCode,
                    report.Error);
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                return reporter.Error(e.Message);
            }
        });

        return cmd;
    }

    private static string? TryResolveGameDir(ParseResult args)
    {
        try
        {
            return GlobalOptions.Paths(args).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return args.GetValue<string?>("--game-dir");
        }
    }

    private static object BuildInspectPayload(SaveInspectionReport r) => new
    {
        r.SavePath,
        r.FileSizeBytes,
        r.GameVersion,
        r.TotalModCount,
        r.Mods,
        r.MissingLocalMods,
        r.MissingDefs,
        r.BrokenScribeRefs,
        r.OrphanedNodes,
        r.ModFilteredCount,
        r.ModFilter,
        r.Warnings,
        r.Truncated,
        r.LeftOut,
    };

    private static object BuildReplayPayload(SaveReplayReport r) => new
    {
        r.SavePath,
        r.ProfileName,
        r.ProfileRoot,
        r.CopiedSavePath,
        r.SaveName,
        r.DryRun,
        r.ActiveMods,
        r.MissingLocalMods,
        r.LaunchArgs,
        r.TicksRequested,
        r.TicksAdvanced,
        r.RunState,
        r.ErrorCount,
        r.WarningCount,
        r.Errors,
        r.Warnings,
        r.LeftOutCount,
        r.ReplayWarnings,
    };
}
