using System.Text;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Mods;
using Subcore.Core.Patching;

namespace Subcore.Core.Lint;

public sealed record PreflightOptions(
    string? GameDir = null,
    SourceIndexHandle? SourceIndex = null,
    DefDatabaseHandle? DefDatabase = null,
    IPatchApplicator? PatchApplicator = null,
    bool IncludeMods = true,
    bool IncludeConflicts = false,
    bool Strict = false,
    int MaxIssues = PreflightService.DefaultMaxIssues,
    AssemblyRedirects? Redirects = null,
    string? DefSkipReason = null,
    string? IndexSkipReason = null);

public sealed record PreflightIssue(
    LintSeverity Severity,
    string Section,
    string Code,
    string Message,
    string? File = null,
    int? Line = null,
    string? FixHint = null);

public sealed record PreflightSectionStatus(
    string Name,
    string Status,
    int Errors,
    int Warnings,
    string Summary);

public sealed record PreflightReport(
    bool Ok,
    string ModRoot,
    string PackageId,
    string StatusLine,
    int ErrorCount,
    int WarningCount,
    int TotalIssues,
    int LeftOut,
    IReadOnlyList<PreflightSectionStatus> Sections,
    IReadOnlyList<PreflightIssue> Issues);

/// <summary>
/// Single-call compound verification combining XML def validation, XML patch dry-run,
/// static Harmony patch verification (plus optional conflict detection), and static mod lint.
/// </summary>
public static class PreflightService
{
    public const int DefaultMaxIssues = 30;
    public const int MaxIssuesCap = 200;

    private static readonly string[] SectionOrder = ["defs", "patches", "harmony", "conflicts", "lint"];

    public static PreflightReport Run(string modRoot, PreflightOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        options ??= new PreflightOptions();

        ModRepo? mod = null;
        try
        {
            if (ModRepo.IsRepo(root))
                mod = ModRepo.Open(root);
        }
        catch (SubcoreException)
        {
            // Reported by ModLinter.
        }

        // Run fast static lint without passing DefDatabase/SourceIndex so defs, patches,
        // and Harmony are not evaluated twice.
        var lintReport = ModLinter.Lint(root, new ModLintOptions(
            GameDir: options.GameDir,
            SourceIndex: null,
            DefDatabase: null,
            IncludeMods: options.IncludeMods));

        var packageId = !string.IsNullOrWhiteSpace(lintReport.PackageId)
            ? lintReport.PackageId
            : mod?.PackageId ?? string.Empty;
        var effectivePkg = string.IsNullOrWhiteSpace(packageId) ? null : packageId;
        var effectiveName = mod?.Name ?? (effectivePkg ?? Path.GetFileName(root));

        var sections = new List<PreflightSectionStatus>(5);
        var issues = new List<PreflightIssue>();

        RunDefs(root, effectivePkg, options, sections, issues);
        RunPatches(root, effectivePkg, effectiveName, options, sections, issues);
        RunHarmony(root, effectivePkg, options, sections, issues);
        if (options.IncludeConflicts)
            RunConflicts(root, effectivePkg, options, sections, issues);
        CollectLint(lintReport, sections, issues);

        var sorted = issues
            .OrderBy(i => i.Severity)
            .ThenBy(i => SectionRank(i.Section))
            .ThenBy(i => i.File ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(i => i.Line ?? 0)
            .ThenBy(i => i.Code, StringComparer.Ordinal)
            .ToList();

        var maxIssues = Math.Clamp(options.MaxIssues <= 0 ? DefaultMaxIssues : options.MaxIssues, 1, MaxIssuesCap);
        var capped = sorted.Count <= maxIssues ? sorted : sorted.Take(maxIssues).ToList();
        var leftOut = Math.Max(0, sorted.Count - capped.Count);
        var errorCount = sorted.Count(i => i.Severity == LintSeverity.Error);
        var warningCount = sorted.Count(i => i.Severity == LintSeverity.Warning);
        var ok = errorCount == 0 && (!options.Strict || warningCount == 0);
        var statusLine = string.Join(", ", sections.Select(s => $"{s.Name}: {s.Summary}"));

        return new PreflightReport(
            Ok: ok,
            ModRoot: root,
            PackageId: packageId,
            StatusLine: statusLine,
            ErrorCount: errorCount,
            WarningCount: warningCount,
            TotalIssues: sorted.Count,
            LeftOut: leftOut,
            Sections: sections,
            Issues: capped);
    }

    public static string FormatReport(PreflightReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Issues.Count == 0)
            return report.StatusLine;

        var sb = new StringBuilder();
        sb.AppendLine(report.StatusLine);

        foreach (var issue in report.Issues)
        {
            var sev = issue.Severity == LintSeverity.Error ? "ERROR" : "WARN";
            var loc = issue.File is not null
                ? issue.Line is int line ? $" {issue.File}:{line}" : $" {issue.File}"
                : string.Empty;
            var hint = string.IsNullOrWhiteSpace(issue.FixHint) ? string.Empty : $" Fix: {issue.FixHint}";
            sb.AppendLine($"[{issue.Section}] {sev} {issue.Code}{loc}: {issue.Message}{hint}");
        }

        if (report.LeftOut > 0)
            sb.AppendLine($"... {report.LeftOut} more issue(s) omitted.");

        return sb.ToString().TrimEnd();
    }

    private static void RunDefs(
        string root,
        string? packageId,
        PreflightOptions options,
        List<PreflightSectionStatus> sections,
        List<PreflightIssue> issues)
    {
        if (options.DefDatabase is null || options.SourceIndex is null)
        {
            var reason = options.DefDatabase is null ? options.DefSkipReason : options.IndexSkipReason;
            if (!string.IsNullOrWhiteSpace(reason))
            {
                issues.Add(new PreflightIssue(LintSeverity.Warning, "defs", "preflight_defs_skipped", $"Defs check skipped: {reason}"));
                sections.Add(new PreflightSectionStatus("defs", "skipped", 0, 1, "skipped (1W)"));
            }
            else
            {
                sections.Add(new PreflightSectionStatus("defs", "skipped", 0, 0, "skipped"));
            }

            return;
        }

        var report = DefQueryService.CheckDefs(
            options.DefDatabase,
            options.SourceIndex,
            packageId,
            root,
            options.IncludeMods);

        var errors = 0;
        var warnings = 0;
        foreach (var group in report.Files)
        {
            foreach (var err in group.Errors)
            {
                errors++;
                issues.Add(new PreflightIssue(
                    LintSeverity.Error,
                    "defs",
                    err.Code,
                    err.Message,
                    ToRelativeOrOriginal(root, err.File),
                    err.Line > 0 ? err.Line : null,
                    err.Fix));
            }

            foreach (var warn in group.Warnings)
            {
                warnings++;
                issues.Add(new PreflightIssue(
                    LintSeverity.Warning,
                    "defs",
                    warn.Code,
                    warn.Message,
                    ToRelativeOrOriginal(root, warn.File),
                    warn.Line > 0 ? warn.Line : null,
                    warn.Fix));
            }
        }

        var status = errors > 0 ? "fail" : warnings > 0 ? "warn" : "ok";
        var summary = errors == 0 && warnings == 0
            ? (report.DefsChecked > 0 ? $"ok ({report.DefsChecked} defs)" : "ok")
            : $"{errors}E {warnings}W";
        sections.Add(new PreflightSectionStatus("defs", status, errors, warnings, summary));
    }

    private static void RunPatches(
        string root,
        string? packageId,
        string modName,
        PreflightOptions options,
        List<PreflightSectionStatus> sections,
        List<PreflightIssue> issues)
    {
        if (options.DefDatabase is null)
        {
            if (!string.IsNullOrWhiteSpace(options.DefSkipReason))
            {
                issues.Add(new PreflightIssue(LintSeverity.Warning, "patches", "preflight_patches_skipped", $"Patch dry-run skipped: {options.DefSkipReason}"));
                sections.Add(new PreflightSectionStatus("patches", "skipped", 0, 1, "skipped (1W)"));
            }
            else
            {
                sections.Add(new PreflightSectionStatus("patches", "skipped", 0, 0, "skipped"));
            }

            return;
        }

        var engine = options.PatchApplicator as PatchEngine ?? new PatchEngine();
        var report = DefQueryService.TestPatches(
            options.DefDatabase,
            engine,
            packageId,
            modName,
            root,
            singlePatchFilePath: null,
            includeMods: options.IncludeMods);

        var errors = 0;
        var warnings = 0;
        foreach (var fileReport in report.Files)
        {
            var rel = ToRelativeOrOriginal(root, fileReport.SourceFile);
            foreach (var warn in fileReport.Warnings)
            {
                warnings++;
                issues.Add(new PreflightIssue(LintSeverity.Warning, "patches", "patch_warning", warn, rel));
            }

            foreach (var op in fileReport.Operations)
            {
                if (op.Status == PatchOperationStatus.Failed)
                {
                    errors++;
                    var failedXPath = FindFailedXPath(op);
                    var xpathSuffix = string.IsNullOrWhiteSpace(failedXPath) ? string.Empty : $" for xpath '{failedXPath}'";
                    issues.Add(new PreflightIssue(
                        LintSeverity.Error,
                        "patches",
                        "patch_operation_failed",
                        $"{op.OperationType} (op #{op.OperationIndex}) failed{xpathSuffix}.",
                        rel,
                        FixHint: "Verify the XPath matches target defs."));
                }
                else if (op.Status == PatchOperationStatus.Unsupported)
                {
                    warnings++;
                    issues.Add(new PreflightIssue(
                        LintSeverity.Warning,
                        "patches",
                        "patch_operation_unsupported",
                        $"{op.OperationType} (op #{op.OperationIndex}) is not supported by dry-run.",
                        rel));
                }

                foreach (var warn in op.Warnings)
                {
                    warnings++;
                    issues.Add(new PreflightIssue(LintSeverity.Warning, "patches", "patch_operation_warning", warn, rel));
                }
            }
        }

        var opsSuffix = report.TotalOperations > 0 ? $" ({report.TotalOperations} ops)" : string.Empty;
        var status = errors > 0 ? "fail" : warnings > 0 ? "warn" : "ok";
        var summary = errors == 0 && warnings == 0
            ? $"ok{opsSuffix}"
            : $"{errors}E {warnings}W{opsSuffix}";
        sections.Add(new PreflightSectionStatus("patches", status, errors, warnings, summary));
    }

    private static void RunHarmony(
        string root,
        string? packageId,
        PreflightOptions options,
        List<PreflightSectionStatus> sections,
        List<PreflightIssue> issues)
    {
        if (options.SourceIndex is null)
        {
            if (!string.IsNullOrWhiteSpace(options.IndexSkipReason))
            {
                issues.Add(new PreflightIssue(LintSeverity.Warning, "harmony", "preflight_harmony_skipped", $"Harmony check skipped: {options.IndexSkipReason}"));
                sections.Add(new PreflightSectionStatus("harmony", "skipped", 0, 1, "skipped (1W)"));
            }
            else
            {
                sections.Add(new PreflightSectionStatus("harmony", "skipped", 0, 0, "skipped"));
            }

            return;
        }

        var report = HarmonyPatchChecker.CheckMod(
            options.SourceIndex,
            root,
            options.GameDir,
            packageId,
            options.Redirects);

        var errors = 0;
        var warnings = 0;

        foreach (var warn in report.ScanWarnings)
        {
            warnings++;
            issues.Add(new PreflightIssue(LintSeverity.Warning, "harmony", "harmony_scan_warning", warn));
        }

        foreach (var obs in report.ObsoleteApiCalls)
        {
            warnings++;
            issues.Add(new PreflightIssue(
                LintSeverity.Warning,
                "harmony",
                "obsolete_harmony_api",
                $"{obs.CallerMethodId} calls obsolete Harmony API '{obs.CalledApi}'.",
                obs.AssemblyName,
                FixHint: obs.Recommendation));
        }

        foreach (var item in report.Items)
        {
            var asmRel = ToRelativeOrOriginal(root, item.Patch.AssemblyPath);
            foreach (var err in item.Errors)
            {
                errors++;
                issues.Add(new PreflightIssue(
                    LintSeverity.Error,
                    "harmony",
                    "harmony_patch_error",
                    $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {err}",
                    asmRel));
            }

            foreach (var warn in item.Warnings)
            {
                warnings++;
                issues.Add(new PreflightIssue(
                    LintSeverity.Warning,
                    "harmony",
                    "harmony_patch_warning",
                    $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {warn}",
                    asmRel));
            }
        }

        var patchSuffix = report.TotalPatches > 0
            ? $" ({report.TotalPatches} {(report.TotalPatches == 1 ? "patch" : "patches")})"
            : string.Empty;
        var status = errors > 0 ? "fail" : warnings > 0 ? "warn" : "ok";
        var summary = errors == 0 && warnings == 0
            ? $"ok{patchSuffix}"
            : $"{errors}E {warnings}W{patchSuffix}";
        sections.Add(new PreflightSectionStatus("harmony", status, errors, warnings, summary));
    }

    private static void RunConflicts(
        string root,
        string? packageId,
        PreflightOptions options,
        List<PreflightSectionStatus> sections,
        List<PreflightIssue> issues)
    {
        if (options.SourceIndex is null)
        {
            if (!string.IsNullOrWhiteSpace(options.IndexSkipReason))
            {
                issues.Add(new PreflightIssue(LintSeverity.Warning, "conflicts", "preflight_conflicts_skipped", $"Conflict check skipped: {options.IndexSkipReason}"));
                sections.Add(new PreflightSectionStatus("conflicts", "skipped", 0, 1, "skipped (1W)"));
            }
            else
            {
                sections.Add(new PreflightSectionStatus("conflicts", "skipped", 0, 0, "skipped"));
            }

            return;
        }

        var report = HarmonyConflictDetector.DetectForMod(
            options.SourceIndex,
            root,
            options.GameDir,
            packageId,
            options.Redirects);

        var errors = 0;
        var warnings = 0;

        if (!string.IsNullOrWhiteSpace(report.Error))
        {
            errors++;
            issues.Add(new PreflightIssue(LintSeverity.Error, "conflicts", "harmony_conflict_error", report.Error));
        }

        foreach (var warn in report.Warnings)
        {
            warnings++;
            issues.Add(new PreflightIssue(LintSeverity.Warning, "conflicts", "harmony_conflict_warning", warn));
        }

        foreach (var conflict in report.Conflicts)
        {
            warnings++;
            var otherMods = string.Join(", ", conflict.OtherPatches
                .Select(p => p.ModPackageId)
                .Distinct(StringComparer.OrdinalIgnoreCase));
            var riskSummary = conflict.Risks.Count > 0
                ? $" ({string.Join("; ", conflict.Risks.Select(r => $"{r.Severity}:{r.Kind}"))})"
                : string.Empty;
            issues.Add(new PreflightIssue(
                LintSeverity.Warning,
                "conflicts",
                "harmony_conflict",
                $"{conflict.TargetDisplay} also patched by {otherMods}{riskSummary}."));
        }

        var status = errors > 0 ? "fail" : warnings > 0 ? "warn" : "ok";
        var summary = errors == 0 && warnings == 0
            ? "ok"
            : report.ConflictingMethodCount > 0
                ? $"{report.ConflictingMethodCount} conflicts ({report.HighRiskCount} high)"
                : $"{errors}E {warnings}W";
        sections.Add(new PreflightSectionStatus("conflicts", status, errors, warnings, summary));
    }

    private static void CollectLint(
        ModLintReport lintReport,
        List<PreflightSectionStatus> sections,
        List<PreflightIssue> issues)
    {
        foreach (var issue in lintReport.Issues)
        {
            issues.Add(new PreflightIssue(
                issue.Severity,
                "lint",
                issue.Code,
                issue.Message,
                issue.File,
                issue.Line,
                issue.FixHint));
        }

        var status = lintReport.ErrorCount > 0 ? "fail" : lintReport.WarningCount > 0 ? "warn" : "ok";
        var summary = lintReport.ErrorCount == 0 && lintReport.WarningCount == 0
            ? "ok"
            : $"{lintReport.ErrorCount}E {lintReport.WarningCount}W";
        sections.Add(new PreflightSectionStatus("lint", status, lintReport.ErrorCount, lintReport.WarningCount, summary));
    }

    private static string? FindFailedXPath(PatchOperationReport op)
    {
        if (!string.IsNullOrWhiteSpace(op.XPath))
            return op.XPath;

        if (op.Children is not null)
        {
            foreach (var child in op.Children)
            {
                if (child.Status == PatchOperationStatus.Failed)
                {
                    var nested = FindFailedXPath(child);
                    if (!string.IsNullOrWhiteSpace(nested))
                        return nested;
                }
            }
        }

        return null;
    }

    private static int SectionRank(string section)
    {
        var idx = Array.IndexOf(SectionOrder, section);
        return idx < 0 ? SectionOrder.Length : idx;
    }

    private static string? ToRelativeOrOriginal(string root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            var full = Path.GetFullPath(path);
            var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(root, full).Replace('\\', '/');
        }
        catch (Exception)
        {
            // Keep original path string if it is already relative or virtual.
        }

        return path.Replace('\\', '/');
    }
}
