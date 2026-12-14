using System.CommandLine;
using Subcore.Core.Docs;

namespace Subcore.Cli.Commands;

/// <summary>CLI command for validating and syncing mod documentation.</summary>
public static class DocsCommand
{
    public static Command Create()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "The mod's folder (defaults to the current folder unless --all is specified).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var checkOpt = new Option<bool>("--check") { Description = "Validate docs and sync state without writing changes." };
        var allOpt = new Option<bool>("--all") { Description = "Process all mods in the configured projects folder." };
        var siteOpt = new Option<string?>("--site") { Description = "Documentation site root path (overrides config.DocsSitePath).", HelpName = "folder" };
        var slugOpt = new Option<string?>("--slug") { Description = "Override docs slug for the mod.", HelpName = "slug" };

        var command = new Command("docs", "Validate, update metadata, and sync RimWorld mod documentation.")
        {
            modArg, checkOpt, allOpt, siteOpt, slugOpt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            var checkOnly = args.GetValue(checkOpt);
            var all = args.GetValue(allOpt);
            var siteOverride = args.GetValue(siteOpt);
            var slugOverride = args.GetValue(slugOpt);

            var config = GlobalOptions.Config();
            var sitePath = !string.IsNullOrWhiteSpace(siteOverride) ? siteOverride : config.DocsSitePath;
            var options = new ModDocsOptions(
                CheckOnly: checkOnly,
                DocsSitePath: sitePath,
                DocsSlugOverride: slugOverride);

            if (all)
            {
                var projectsDir = GlobalOptions.Paths(args).ProjectsDir().Path;
                var allResult = ModDocsService.ProcessAll(projectsDir, config.IgnoreProjects, options);
                var exitCode = allResult.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    ModDocsService.FormatAllReport(allResult),
                    BuildAllPayload(allResult),
                    exitCode);
            }

            var modRoot = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var result = ModDocsService.ProcessMod(modRoot, options);
            var singleExitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                ModDocsService.FormatReport(result),
                BuildSinglePayload(result),
                singleExitCode);
        });

        return command;
    }

    private static object BuildSinglePayload(ModDocsResult r) => new
    {
        r.ModRoot,
        r.PackageId,
        r.DocsSlug,
        r.PagesChecked,
        r.UpdatedPages,
        r.Synced,
        r.SyncTargetDir,
        r.SyncedFileCount,
        r.RemovedStaleFiles,
        r.Issues,
    };

    private static object BuildAllPayload(AllModDocsResult r) => new
    {
        r.ModsProcessed,
        r.ModsFailed,
        Mods = r.Mods.Select(BuildSinglePayload).ToList(),
    };
}
