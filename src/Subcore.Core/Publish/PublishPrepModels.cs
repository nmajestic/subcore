namespace Subcore.Core.Publish;

public enum VersionBumpKind
{
    None,
    Patch,
    Minor,
    Major,
}

public sealed record PublishPrepRequest(
    string ModRoot,
    VersionBumpKind Bump = VersionBumpKind.None,
    string? ExplicitVersion = null,
    string? ChangelogNote = null,
    string? OutputDir = null,
    bool DryRun = false,
    bool SkipBuild = false,
    bool RequirePreview = true,
    Func<string, (bool Ok, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)>? LintGate = null);

public sealed record PublishPrepResult(
    bool Ok,
    string ModRoot,
    string PackageId,
    string? OldVersion,
    string? NewVersion,
    bool PreservedPublishedFileId,
    string? PublishedFileId,
    string? ReleaseFolder,
    string? ZipPath,
    int FileCount,
    IReadOnlyList<string> UpdatedFiles,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Checklist);
