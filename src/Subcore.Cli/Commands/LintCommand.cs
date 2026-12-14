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

        var command = new Command("lint", "Run static checks on a RimWorld 1.7 mod repository.")
        {
            modArg, onlyOpt, skipOpt, strictOpt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            var modRoot = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var onlySet = ParseCsvSet(args.GetValue(onlyOpt));
            var skipSet = ParseCsvSet(args.GetValue(skipOpt));
            var strict = args.GetValue(strictOpt);

            var gameDir = TryResolveGameDir(args);
            var report = ModLinter.Lint(modRoot, new ModLintOptions(GameDir: gameDir));
            report = FilterReport(report, onlySet, skipSet);

            var passed = report.Ok && (!strict || report.WarningCount == 0);
            var exitCode = passed ? ExitCodes.Success : ExitCodes.Failure;
            var error = !passed && strict && report.Ok && report.WarningCount > 0
                ? $"Lint failed in --strict mode with {report.WarningCount} warning(s)."
                : null;

            return reporter.Finish(ModLinter.FormatReport(report), BuildPayload(report), exitCode, error);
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

    private static ModLintReport FilterReport(
        ModLintReport report,
        HashSet<string>? onlySet,
        HashSet<string>? skipSet)
    {
        if (onlySet is null && skipSet is null)
            return report;

        var filtered = report.Issues
            .Where(i => onlySet is null || onlySet.Contains(i.Area))
            .Where(i => skipSet is null || !skipSet.Contains(i.Area))
            .ToList();

        var errorCount = filtered.Count(i => i.Severity == LintSeverity.Error);
        var warningCount = filtered.Count(i => i.Severity == LintSeverity.Warning);
        var countsByArea = filtered
            .GroupBy(i => i.Area, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        return report with
        {
            Ok = errorCount == 0,
            ErrorCount = errorCount,
            WarningCount = warningCount,
            Issues = filtered,
            CountsByArea = countsByArea,
        };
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
}
