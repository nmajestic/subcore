using System.Globalization;
using System.Text;

namespace Subcore.Core.Lint;

internal readonly record struct FindingKey(
    LintSeverity Severity,
    string Area,
    string Code,
    string File,
    int? Line,
    string Message);

internal static class ModCompatReportFormatter
{
    private static readonly string[] AreaOrder = ["layout", "defs", "patches", "harmony"];

    internal static void MergeProfileFindings(
        string profileName,
        List<ProfileFinding> profileIssues,
        Dictionary<FindingKey, (ProfileFinding Sample, List<string> Profiles)> deduplicated)
    {
        foreach (var issue in profileIssues)
        {
            var key = new FindingKey(
                issue.Severity,
                issue.Area,
                issue.Code,
                issue.File ?? string.Empty,
                issue.Line,
                issue.Message);

            if (!deduplicated.TryGetValue(key, out var bucket))
            {
                bucket = (issue, []);
                deduplicated[key] = bucket;
            }

            if (!bucket.Profiles.Contains(profileName, StringComparer.OrdinalIgnoreCase))
                bucket.Profiles.Add(profileName);
        }
    }

    internal static ModCompatReport BuildReport(
        string root,
        TargetModInfo targetInfo,
        List<CompatProfileSummary> profileSummaries,
        Dictionary<FindingKey, (ProfileFinding Sample, List<string> Profiles)> deduplicated)
    {
        var uniqueIssues = deduplicated.Values
            .Select(entry => new CompatIssue(
                Severity: entry.Sample.Severity,
                Area: entry.Sample.Area,
                Code: entry.Sample.Code,
                Message: entry.Sample.Message,
                Profiles: entry.Profiles,
                File: entry.Sample.File,
                Line: entry.Sample.Line,
                FixHint: entry.Sample.FixHint))
            .OrderBy(i => i.Severity)
            .ThenBy(i => AreaRank(i.Area))
            .ThenBy(i => i.Area, StringComparer.Ordinal)
            .ThenBy(i => i.File ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(i => i.Line ?? 0)
            .ThenBy(i => i.Code, StringComparer.Ordinal)
            .ThenBy(i => i.Message, StringComparer.Ordinal)
            .ToList();

        var uniqueErrorCount = uniqueIssues.Count(i => i.Severity == LintSeverity.Error);
        var uniqueWarningCount = uniqueIssues.Count(i => i.Severity == LintSeverity.Warning);

        return new ModCompatReport(
            Ok: uniqueErrorCount == 0,
            ModRoot: root,
            PackageId: targetInfo.PackageId,
            ModName: targetInfo.ModName,
            ProfileCount: profileSummaries.Count,
            ErrorCount: uniqueErrorCount,
            WarningCount: uniqueWarningCount,
            Profiles: profileSummaries,
            Issues: uniqueIssues);
    }

    internal static string FormatReport(ModCompatReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var id = string.IsNullOrWhiteSpace(report.PackageId) ? Path.GetFileName(report.ModRoot) : report.PackageId;
        var errWord = report.ErrorCount == 1 ? "error" : "errors";
        var warnWord = report.WarningCount == 1 ? "warning" : "warnings";
        var profWord = report.ProfileCount == 1 ? "profile" : "profiles";
        sb.AppendLine($"Compat {(report.Ok ? "PASSED" : "FAILED")}: {id} ({report.ProfileCount} {profWord}, {report.ErrorCount} unique {errWord}, {report.WarningCount} unique {warnWord})");

        if (report.Profiles.Count > 0)
        {
            var rows = report.Profiles
                .Select(p => new[]
                {
                    p.Profile,
                    FormatDefsCell(p),
                    FormatPatchesCell(p),
                    FormatHarmonyCell(p),
                    p.WarningCount.ToString(CultureInfo.InvariantCulture),
                })
                .ToList();

            string[] headers = ["profile", "defs", "patches", "harmony", "warnings"];
            var widths = new int[headers.Length];
            for (var c = 0; c < headers.Length; c++)
            {
                widths[c] = headers[c].Length;
                foreach (var row in rows)
                {
                    if (row[c].Length > widths[c])
                        widths[c] = row[c].Length;
                }
            }

            sb.AppendLine();
            AppendTableRow(sb, headers, widths);
            AppendTableSeparator(sb, widths);
            foreach (var row in rows)
                AppendTableRow(sb, row, widths);
        }

        if (report.Issues.Count == 0)
            return sb.ToString().TrimEnd();

        sb.AppendLine();
        sb.AppendLine($"Findings ({report.Issues.Count} unique):");
        foreach (var issue in report.Issues)
        {
            var sev = issue.Severity == LintSeverity.Error ? "ERROR" : "WARN";
            var profileList = string.Join(", ", issue.Profiles);
            var loc = issue.File is not null
                ? issue.Line is int line ? $" ({issue.File}:{line})" : $" ({issue.File})"
                : string.Empty;
            var hint = string.IsNullOrWhiteSpace(issue.FixHint) ? string.Empty : $" Fix: {issue.FixHint}";
            sb.AppendLine($"  {sev} [{profileList}] {issue.Area}/{issue.Code}{loc}: {issue.Message}{hint}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatDefsCell(CompatProfileSummary p)
    {
        var totalErrors = p.DefErrorCount + p.LayoutErrorCount;
        return totalErrors > 0 ? $"FAIL ({totalErrors})" : $"ok ({p.ActiveDefCount})";
    }

    private static string FormatPatchesCell(CompatProfileSummary p)
    {
        return p.PatchErrorCount > 0 ? $"FAIL ({p.PatchErrorCount})" : $"ok ({p.PatchOperationCount})";
    }

    private static string FormatHarmonyCell(CompatProfileSummary p)
    {
        if (p.HarmonyErrorCount > 0)
            return $"FAIL ({p.HarmonyErrorCount})";
        if (!p.HarmonyChecked)
            return "-";
        if (p.HarmonyConflictCount > 0)
            return $"warn ({p.HarmonyConflictCount})";
        return $"ok ({p.HarmonyPatchCount})";
    }

    private static void AppendTableRow(StringBuilder sb, string[] cells, int[] widths)
    {
        sb.Append('|');
        for (var i = 0; i < cells.Length; i++)
        {
            sb.Append(' ');
            sb.Append(cells[i].PadRight(widths[i]));
            sb.Append(" |");
        }
        sb.AppendLine();
    }

    private static void AppendTableSeparator(StringBuilder sb, int[] widths)
    {
        sb.Append('|');
        for (var i = 0; i < widths.Length; i++)
        {
            sb.Append(' ');
            sb.Append('-', widths[i]);
            sb.Append(" |");
        }
        sb.AppendLine();
    }

    private static int AreaRank(string area)
    {
        var idx = Array.IndexOf(AreaOrder, area);
        return idx < 0 ? AreaOrder.Length : idx;
    }
}
