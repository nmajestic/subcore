using System.CommandLine;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Commands;

public static class AgentsCommand
{
    public static Command Create()
    {
        var command = new Command("agents", "Generate, sync, and verify compact, repo-aware AGENTS.md files and host shims.");
        command.Subcommands.Add(CreateInit());
        command.Subcommands.Add(CreateSync());
        command.Subcommands.Add(CreateCheck());
        return command;
    }

    private static Command CreateInit()
    {
        var modArg = CreateModArg();
        var modeOpt = CreateModeOpt();
        var shimsOpt = CreateShimsOpt();
        var workspaceOpt = CreateWorkspaceOpt();
        var overwriteOpt = CreateOverwriteOpt();
        var t3Opt = CreateT3Opt();

        var cmd = new Command("init", "Generate or initialize AGENTS.md and host shims for a mod or workspace.")
        {
            modArg, modeOpt, shimsOpt, workspaceOpt, overwriteOpt, t3Opt,
        };

        cmd.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            if (!TryParseCommon(args, modeOpt, shimsOpt, out var mode, out var shims, out var parseError))
                return reporter.Error(parseError!);

            var workspace = args.GetValue(workspaceOpt);
            var overwrite = args.GetValue(overwriteOpt);
            var t3 = args.GetValue(t3Opt);
            var targetDir = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var config = GlobalOptions.Config();
            var ignore = workspace ? config.IgnoreProjects : null;

            var result = AgentsFileGenerator.Init(new AgentsRequest(
                TargetDir: targetDir,
                Mode: mode,
                Shims: shims,
                Workspace: workspace,
                Overwrite: overwrite,
                IgnoreProjects: ignore,
                T3: t3,
                GlobalModels: config.Models));

            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                result.Ok ? AgentsFileGenerator.FormatReport(result) : null,
                BuildSinglePayload(result),
                exitCode,
                result.Error);
        });

        return cmd;
    }

    private static Command CreateSync()
    {
        var modArg = CreateModArg();
        var allOpt = CreateAllOpt();
        var modeOpt = CreateModeOpt();
        var shimsOpt = CreateShimsOpt();
        var workspaceOpt = CreateWorkspaceOpt();
        var overwriteOpt = CreateOverwriteOpt();
        var t3Opt = CreateT3Opt();

        var cmd = new Command("sync", "Sync managed AGENTS.md blocks and host shims without overwriting custom notes.")
        {
            modArg, allOpt, modeOpt, shimsOpt, workspaceOpt, overwriteOpt, t3Opt,
        };

        cmd.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            if (!TryParseCommon(args, modeOpt, shimsOpt, out var mode, out var shims, out var parseError))
                return reporter.Error(parseError!);

            var all = args.GetValue(allOpt);
            var workspace = args.GetValue(workspaceOpt);
            var overwrite = args.GetValue(overwriteOpt);
            var t3 = args.GetValue(t3Opt);
            var config = GlobalOptions.Config();

            if (all)
            {
                var projectsDir = GlobalOptions.Paths(args).ProjectsDir().Path;
                var allResult = AgentsFileGenerator.SyncAll(
                    projectsDir,
                    config.IgnoreProjects,
                    mode,
                    shims,
                    includeWorkspace: workspace,
                    overwrite: overwrite,
                    t3: t3,
                    globalModels: config.Models);

                var exitCode = allResult.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    AgentsFileGenerator.FormatAllReport(allResult),
                    BuildAllPayload(allResult),
                    exitCode,
                    allResult.Error);
            }

            var targetDir = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var result = AgentsFileGenerator.Sync(new AgentsRequest(
                TargetDir: targetDir,
                Mode: mode,
                Shims: shims,
                Workspace: workspace,
                Overwrite: overwrite,
                IgnoreProjects: workspace ? config.IgnoreProjects : null,
                T3: t3,
                GlobalModels: config.Models));

            var singleExitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                result.Ok ? AgentsFileGenerator.FormatReport(result) : null,
                BuildSinglePayload(result),
                singleExitCode,
                result.Error);
        });

        return cmd;
    }

    private static Command CreateCheck()
    {
        var modArg = CreateModArg();
        var allOpt = CreateAllOpt();
        var modeOpt = CreateModeOpt();
        var shimsOpt = CreateShimsOpt();
        var workspaceOpt = CreateWorkspaceOpt();

        var cmd = new Command("check", "Verify AGENTS.md and host shims are present and up to date (non-zero on drift).")
        {
            modArg, allOpt, modeOpt, shimsOpt, workspaceOpt,
        };

        cmd.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            if (!TryParseCommon(args, modeOpt, shimsOpt, out var mode, out var shims, out var parseError))
                return reporter.Error(parseError!);

            var all = args.GetValue(allOpt);
            var workspace = args.GetValue(workspaceOpt);
            var config = GlobalOptions.Config();

            if (all)
            {
                var projectsDir = GlobalOptions.Paths(args).ProjectsDir().Path;
                var allResult = AgentsFileGenerator.CheckAll(
                    projectsDir,
                    config.IgnoreProjects,
                    mode,
                    shims,
                    includeWorkspace: workspace,
                    globalModels: config.Models);

                var exitCode = allResult.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    AgentsFileGenerator.FormatAllReport(allResult),
                    BuildAllPayload(allResult),
                    exitCode,
                    allResult.Error);
            }

            var targetDir = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var result = AgentsFileGenerator.Check(new AgentsRequest(
                TargetDir: targetDir,
                Mode: mode,
                Shims: shims,
                Workspace: workspace,
                IgnoreProjects: workspace ? config.IgnoreProjects : null,
                GlobalModels: config.Models));

            var singleExitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                AgentsFileGenerator.FormatReport(result),
                BuildSinglePayload(result),
                singleExitCode,
                result.Error);
        });

        return cmd;
    }

    private static Argument<string?> CreateModArg() => new("mod")
    {
        Description = "Mod folder or workspace directory (defaults to the current folder).",
        Arity = ArgumentArity.ZeroOrOne,
    };

    private static Option<string> CreateModeOpt() => new("--mode")
    {
        Description = "Instruction mode: mcp, cli, or both.",
        DefaultValueFactory = _ => "mcp",
        HelpName = "mode",
    };

    private static Option<string?> CreateShimsOpt() => new("--shims")
    {
        Description = "Comma-separated host shims to manage: claude, gemini, cursor, or none (default: claude).",
        HelpName = "csv",
    };

    private static Option<bool> CreateWorkspaceOpt() => new("--workspace")
    {
        Description = "Generate/sync/check a multi-mod workspace AGENTS.md instead of a single mod.",
    };

    private static Option<bool> CreateAllOpt() => new("--all")
    {
        Description = "Process all mods in the configured projects folder.",
    };

    private static Option<bool> CreateOverwriteOpt() => new("--overwrite")
    {
        Description = "Overwrite entire AGENTS.md and custom host shim files instead of merging.",
    };

    private static Option<bool> CreateT3Opt() => new("--t3")
    {
        Description = "Generate or non-destructively merge an opt-in t3.json preset for T3 Code.",
    };

    private static bool TryParseCommon(
        ParseResult args,
        Option<string> modeOpt,
        Option<string?> shimsOpt,
        out AgentsToolMode mode,
        out IReadOnlyList<AgentsHostShim> shims,
        out string? error)
    {
        shims = AgentsFileGenerator.DefaultShims;
        if (!AgentsFileGenerator.TryParseMode(args.GetValue(modeOpt), out mode, out error))
            return false;

        return AgentsFileGenerator.TryParseShims(args.GetValue(shimsOpt), out shims, out error);
    }

    private static object BuildSinglePayload(AgentsActionResult r) => new
    {
        r.Operation,
        r.TargetDir,
        r.Workspace,
        Mode = r.Mode.ToString().ToLowerInvariant(),
        Status = FormatCheckStatus(r.Status),
        r.Changed,
        r.AgentsPath,
        r.ManagedByteCount,
        r.TotalByteCount,
        r.PackageId,
        r.Kind,
        Shims = r.Shims.Select(s => new
        {
            Shim = s.Shim.ToString().ToLowerInvariant(),
            s.RelativePath,
            Status = FormatShimStatus(s.Status),
            s.Note,
        }).ToList(),
        r.Reasons,
        r.Warnings,
        r.DiffSummary,
    };

    private static object BuildAllPayload(AllAgentsResult r) => new
    {
        r.Operation,
        r.ProjectsDir,
        r.ModsProcessed,
        r.ModsChanged,
        r.ModsFailed,
        Workspace = r.WorkspaceResult is null ? null : BuildSinglePayload(r.WorkspaceResult),
        Mods = r.Mods.Select(BuildSinglePayload).ToList(),
    };

    private static string FormatCheckStatus(AgentsCheckStatus status) => status switch
    {
        AgentsCheckStatus.UpToDate => "up_to_date",
        AgentsCheckStatus.Drifted => "drifted",
        AgentsCheckStatus.Missing => "missing",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static string FormatShimStatus(AgentsShimStatus status) => status switch
    {
        AgentsShimStatus.UpToDate => "up_to_date",
        AgentsShimStatus.Created => "created",
        AgentsShimStatus.Updated => "updated",
        AgentsShimStatus.Missing => "missing",
        AgentsShimStatus.CustomPreserved => "custom_preserved",
        _ => status.ToString().ToLowerInvariant(),
    };
}
