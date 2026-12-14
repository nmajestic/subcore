using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;

namespace Subcore.Cli.Commands;

internal static class PatchCommand
{
    public static Command Create()
    {
        var command = new Command("patch", "Dry-run and inspect RimWorld XML patches.");
        command.Subcommands.Add(CreateTest());
        return command;
    }

    private static Command CreateTest()
    {
        var targetArg = new Argument<string?>("target")
        {
            Description = "Mod folder, packageId, name, or single patch .xml file (defaults to current mod repo).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var fileOpt = new Option<string?>("--file") { Description = "Single patch .xml file to test.", HelpName = "path" };
        var modOpt = new Option<string?>("--mod") { Description = "Mod folder, packageId, or name context.", HelpName = "mod" };
        var noModsOpt = new Option<bool>("--no-mods") { Description = "Exclude non-official mods." };

        var sub = new Command("test", "Dry-run XML patch operations against loaded defs.")
        {
            targetArg, fileOpt, modOpt, noModsOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg);
            var fileOption = args.GetValue(fileOpt);
            var modOption = args.GetValue(modOpt);
            var includeMods = !args.GetValue(noModsOpt);

            string? singlePatchFile = fileOption;
            string? modArg = modOption;

            if (!string.IsNullOrWhiteSpace(target))
            {
                if (singlePatchFile is null &&
                    target.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(target))
                {
                    singlePatchFile = target;
                }
                else if (modArg is null)
                {
                    modArg = target;
                }
            }

            var host = HostEnvironment.Current;
            var config = GlobalOptions.Config();
            var overrides = new PathOverrides(
                args.GetValue<string?>("--projects-dir"),
                args.GetValue<string?>("--game-dir"),
                args.GetValue<string?>("--mods-dir"));

            var (targetPkg, targetName, targetRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, modArg);
            IReadOnlyList<string>? extraPaths = targetRoot is not null ? [targetRoot] : null;
            var defHandle = new DefDatabaseManager(host, config, overrides).EnsureReady(
                includeMods: includeMods,
                extraModPaths: extraPaths);

            var report = DefQueryService.TestPatches(
                defHandle,
                new PatchEngine(),
                targetPkg,
                targetName,
                targetRoot,
                singlePatchFile,
                includeMods);

            var reporter = Reporter.For(args);
            var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(FormatTestText(report), BuildTestPayload(report), exitCode);
        });

        return sub;
    }

    private static string FormatTestText(PatchDryRunReport report)
    {
        var lines = new List<string>
        {
            $"{(report.Ok ? "PASS" : "FAIL")} patch test {report.TargetMod}: {report.FilesTested} files, {report.TotalOperations} ops ({report.SucceededOperations} ok, {report.FailedOperations} failed, {report.SkippedOperations} skipped, {report.UnsupportedOperations} unsupported)",
        };

        foreach (var file in report.Files)
        {
            lines.Add($"  {(file.Ok ? "OK" : "FAIL")} {file.SourceFile} ({file.SucceededCount}/{file.Operations.Count})");
            foreach (var warning in file.Warnings)
                lines.Add($"    WARN: {warning}");

            foreach (var op in file.Operations)
            {
                if (op.Status != PatchOperationStatus.Succeeded || op.Warnings.Count > 0)
                {
                    lines.Add($"    [{op.OperationIndex}] {op.Status} {op.OperationType} xpath={op.XPath ?? "-"} matched={op.MatchedCount}");
                    foreach (var w in op.Warnings)
                        lines.Add($"      {w}");
                }
            }
        }

        return string.Join('\n', lines);
    }

    private static object BuildTestPayload(PatchDryRunReport r) => new
    {
        r.TargetMod,
        r.FilesTested,
        r.TotalOperations,
        r.SucceededOperations,
        r.FailedOperations,
        r.SkippedOperations,
        r.UnsupportedOperations,
        r.Files,
    };
}
