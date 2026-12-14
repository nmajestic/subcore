namespace Subcore.Core.Release;

public sealed record ReleaseAssetInfo(
    string TagName,
    string Version,
    string TarballUrl,
    string ChecksumsUrl,
    string? ReleaseNotes,
    DateTimeOffset? PublishedAt);

public sealed record UpdateCheckResult(
    bool Ok,
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    ReleaseAssetInfo? Release,
    string? Error);

public sealed record UpdateApplyResult(
    bool Ok,
    string CurrentVersion,
    string? NewVersion,
    bool Updated,
    string? InstallDir,
    string? ReleaseNotes,
    bool HostsRefreshed,
    bool RestartMcpReminder,
    IReadOnlyList<string> Warnings,
    string? Error);
