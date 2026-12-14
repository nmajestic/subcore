namespace Subcore.Core.Defs;

public enum DefIssueSeverity
{
    Error,
    Warning,
}

public sealed record DefValidationIssue(
    DefIssueSeverity Severity,
    string Code,
    string File,
    int Line,
    string? DefName,
    string Message,
    string? Fix);

public sealed record DefValidationFileGroup(
    string File,
    IReadOnlyList<DefValidationIssue> Errors,
    IReadOnlyList<DefValidationIssue> Warnings);

public sealed record DefValidationReport(
    bool Ok,
    string TargetMod,
    int DefsChecked,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<DefValidationFileGroup> Files);
