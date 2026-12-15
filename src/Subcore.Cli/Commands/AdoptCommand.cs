using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Commands;

/// <summary>CLI command for adopting an existing RimWorld mod repository into Subcore.</summary>
public static class AdoptCommand
{
    public static Command Create()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "The mod's folder (defaults to the current folder).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var dryRunOpt = new Option<bool>("--dry-run") { Description = "Preview the adoption plan without modifying disk." };
        var branchOpt = new Option<string>("--branch")
        {
            Description = "Git branch name to create for the adoption.",
            DefaultValueFactory = _ => "subcore/adopt",
            HelpName = "name",
        };
        var noBranchOpt = new Option<bool>("--no-branch") { Description = "Skip creating a new git branch when adopting." };
        var allowUnrecognizedOpt = new Option<bool>("--allow-unrecognized") { Description = "Allow unrecognized top-level items instead of failing." };
        var docsSlugOpt = new Option<string?>("--docs-slug") { Description = "Override docs_slug in subcore.json.", HelpName = "slug" };
        var t3Opt = new Option<bool>("--t3") { Description = "Generate or merge an opt-in t3.json preset for T3 Code." };

        var command = new Command("adopt", "Adopt an existing RimWorld mod repository into Subcore.")
        {
            modArg, dryRunOpt, branchOpt, noBranchOpt, allowUnrecognizedOpt, docsSlugOpt, t3Opt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            var repoRoot = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var dryRun = args.GetValue(dryRunOpt);
            var branch = args.GetValue(branchOpt) ?? "subcore/adopt";
            var noBranch = args.GetValue(noBranchOpt);
            var allowUnrecognized = args.GetValue(allowUnrecognizedOpt);
            var docsSlug = args.GetValue(docsSlugOpt);
            var t3 = args.GetValue(t3Opt);

            var hasGit = Directory.Exists(Path.Combine(repoRoot, ".git")) || File.Exists(Path.Combine(repoRoot, ".git"));
            if (!dryRun && noBranch && hasGit)
            {
                return reporter.Error("--no-branch is not supported on a git repository because adoption always isolates changes on a dedicated branch.");
            }

            if (!dryRun && !allowUnrecognized)
            {
                var precheck = ModAdoptService.Adopt(new ModAdoptRequest(
                    RepoRoot: repoRoot,
                    DryRun: true,
                    Confirm: false,
                    BranchName: branch,
                    T3: t3));

                if (!precheck.Ok)
                    return reporter.Finish(null, BuildPayload(precheck), ExitCodes.Failure, precheck.Error);

                if (precheck.UnknownTopLevelItems.Count > 0)
                {
                    var err = $"Unrecognized top-level items found: {string.Join(", ", precheck.UnknownTopLevelItems)}. Re-run with --allow-unrecognized to keep them.";
                    return reporter.Finish(ModAdoptService.FormatReport(precheck), BuildPayload(precheck), ExitCodes.Failure, err);
                }
            }

            var result = ModAdoptService.Adopt(new ModAdoptRequest(
                RepoRoot: repoRoot,
                DryRun: dryRun,
                Confirm: !dryRun,
                BranchName: branch,
                T3: t3));

            if (!result.Ok)
                return reporter.Finish(null, BuildPayload(result), ExitCodes.Failure, result.Error);

            if (!allowUnrecognized && result.UnknownTopLevelItems.Count > 0)
            {
                var err = $"Unrecognized top-level items found: {string.Join(", ", result.UnknownTopLevelItems)}. Re-run with --allow-unrecognized to allow them.";
                return reporter.Finish(ModAdoptService.FormatReport(result), BuildPayload(result), ExitCodes.Failure, err);
            }

            if (!dryRun && !string.IsNullOrWhiteSpace(docsSlug))
                ApplyDocsSlug(result.RepoRoot, docsSlug.Trim());

            return reporter.Finish(ModAdoptService.FormatReport(result), BuildPayload(result));
        });

        return command;
    }

    private static void ApplyDocsSlug(string repoRoot, string docsSlug)
    {
        var subcoreJsonPath = Path.Combine(repoRoot, "subcore.json");
        JsonObject obj;
        if (File.Exists(subcoreJsonPath))
        {
            obj = JsonNode.Parse(File.ReadAllText(subcoreJsonPath))?.AsObject() ?? [];
        }
        else
        {
            obj = [];
        }

        obj["docs_slug"] = docsSlug;
        File.WriteAllText(
            subcoreJsonPath,
            obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static object BuildPayload(ModAdoptResult r) => new
    {
        r.RepoRoot,
        r.PackageId,
        r.DryRun,
        r.BranchName,
        r.Plan,
        r.DeletedPaths,
        r.UnknownTopLevelItems,
        r.RegeneratedFiles,
        r.Warnings,
    };
}
