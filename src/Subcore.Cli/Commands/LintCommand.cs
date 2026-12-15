using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Lint;

namespace Subcore.Cli.Commands;

/// <summary>CLI command for running the static RimWorld 1.7 mod linter.</summary>
public static class LintCommand
{
    public static Command Create()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "The mod's folder (defaults to the current folder).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var onlyOpt = new Option<string?>("--only") { Description = "Comma-separated lint categories to include.", HelpName = "csv" };
        var skipOpt = new Option<string?>("--skip") { Description = "Comma-separated lint categories to skip.", HelpName = "csv" };
        var strictOpt = new Option<bool>("--strict") { Description = "Fail on warnings as well as errors." };
        var fixOpt = new Option<bool>("--fix") { Description = "Apply safe, deterministic auto-fixes and re-run lint." };

        var command = new Command("lint", "Run static checks on a RimWorld 1.7 mod repository.")
        {
            modArg, onlyOpt, skipOpt, strictOpt, fixOpt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            try
            {
                var modRoot = Path.GetFullPath(args.GetValue(modArg) ?? ".");
                var onlySet = ParseCsvSet(args.GetValue(onlyOpt));
                var skipSet = ParseCsvSet(args.GetValue(skipOpt));
                var strict = args.GetValue(strictOpt);
                var fix = args.GetValue(fixOpt);

                var gameDir = TryResolveGameDir(args);
                var options = new ModLintOptions(GameDir: gameDir);

                if (fix)
                {
                    var fixReport = ModLintFixer.Fix(modRoot, options, onlySet, skipSet);
                    var remaining = fixReport.RemainingReport;
                    var fixPassed = remaining.Ok && (!strict || remaining.WarningCount == 0);
                    var fixExitCode = fixPassed ? ExitCodes.Success : ExitCodes.Failure;
                    var fixError = !fixPassed && strict && remaining.Ok && remaining.WarningCount > 0
                        ? $"Lint failed in --strict mode with {remaining.WarningCount} warning(s)."
                        : null;

                    return reporter.Finish(
                        ModLintFixer.FormatReport(fixReport),
                        BuildFixPayload(fixReport),
                        fixExitCode,
                        fixError);
                }

                var report = ModLinter.Lint(modRoot, options);
                report = ModLinter.FilterReport(report, onlySet, skipSet);

                var passed = report.Ok && (!strict || report.WarningCount == 0);
                var exitCode = passed ? ExitCodes.Success : ExitCodes.Failure;
                var error = !passed && strict && report.Ok && report.WarningCount > 0
                    ? $"Lint failed in --strict mode with {report.WarningCount} warning(s)."
                    : null;

                return reporter.Finish(ModLinter.FormatReport(report), BuildPayload(report), exitCode, error);
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                return reporter.Error(e.Message);
            }
        });

        return command;
    }

    private static HashSet<string>? ParseCsvSet(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return null;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0)
                set.Add(part);
        }

        return set.Count > 0 ? set : null;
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

    private static object BuildPayload(ModLintReport r) => new
    {
        r.ModRoot,
        r.PackageId,
        r.ErrorCount,
        r.WarningCount,
        r.Issues,
        r.CountsByArea,
    };

    private static object BuildFixPayload(ModLintFixReport fix)
    {
        var r = fix.RemainingReport;
        return new
        {
            r.ModRoot,
            r.PackageId,
            r.ErrorCount,
            r.WarningCount,
            r.Issues,
            r.CountsByArea,
            fix.InitialErrorCount,
            fix.InitialWarningCount,
            AppliedFixCount = fix.AppliedFixes.Count,
            fix.AppliedFixes,
        };
    }
}
