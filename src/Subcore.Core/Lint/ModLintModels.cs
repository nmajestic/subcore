using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Core.Lint;

public enum LintSeverity
{
    Error,
    Warning,
}

public sealed record LintIssue(
    LintSeverity Severity,
    string Area,
    string Code,
    string Message,
    string? File = null,
    int? Line = null,
    string? FixHint = null);

public sealed record ModLintOptions(
    string? GameDir = null,
    SourceIndexHandle? SourceIndex = null,
    DefDatabaseHandle? DefDatabase = null,
    IPatchApplicator? PatchApplicator = null,
    bool IncludeMods = true,
    bool CheckShaders = true,
    Func<string, IReadOnlyList<LintIssue>>? DocsChecker = null);

public sealed record ModLintReport(
    bool Ok,
    string ModRoot,
    string PackageId,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<LintIssue> Issues,
    IReadOnlyDictionary<string, int> CountsByArea);

public sealed record AppliedLintFix(
    string Area,
    string Code,
    string File,
    string Description);

public sealed record ModLintFixReport(
    IReadOnlyList<AppliedLintFix> AppliedFixes,
    ModLintReport RemainingReport,
    int InitialErrorCount,
    int InitialWarningCount);
