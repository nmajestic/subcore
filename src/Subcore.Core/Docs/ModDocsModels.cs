namespace Subcore.Core.Docs;

public enum DocsIssueSeverity
{
    Error,
    Warning,
}

public sealed record DocsIssue(
    DocsIssueSeverity Severity,
    string Code,
    string Message,
    string? File = null,
    int? Line = null);

public sealed record ModDocsOptions(
    bool CheckOnly = false,
    string? DocsSitePath = null,
    string? DocsSlugOverride = null);

public sealed record ModDocsResult(
    bool Ok,
    string ModRoot,
    string PackageId,
    string DocsSlug,
    int PagesChecked,
    int UpdatedPages,
    bool Synced,
    string? SyncTargetDir,
    int SyncedFileCount,
    int RemovedStaleFiles,
    IReadOnlyList<DocsIssue> Issues);

public sealed record AllModDocsResult(
    bool Ok,
    int ModsProcessed,
    int ModsFailed,
    IReadOnlyList<ModDocsResult> Mods);
