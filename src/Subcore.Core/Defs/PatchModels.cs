namespace Subcore.Core.Defs;

public enum PatchOperationStatus
{
    Succeeded,
    Failed,
    Skipped,
    Unsupported,
}

public sealed record PatchOperationReport(
    int OperationIndex,
    string OperationType,
    string? XPath,
    string SuccessMode,
    PatchOperationStatus Status,
    int MatchedCount,
    string? BeforeSnippet,
    string? AfterSnippet,
    IReadOnlyList<string> AffectedDefKeys,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PatchOperationReport>? Children = null);

public sealed record PatchFileReport(
    string ModPackageId,
    string ModName,
    string SourceFile,
    bool Ok,
    int SucceededCount,
    int FailedCount,
    int SkippedCount,
    int UnsupportedCount,
    IReadOnlyList<PatchOperationReport> Operations,
    IReadOnlyList<string> Warnings);

public sealed record PatchDryRunReport(
    bool Ok,
    string TargetMod,
    int FilesTested,
    int TotalOperations,
    int SucceededOperations,
    int FailedOperations,
    int SkippedOperations,
    int UnsupportedOperations,
    IReadOnlyList<PatchFileReport> Files);
