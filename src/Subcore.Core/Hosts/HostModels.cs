using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public enum HostKind
{
    ClaudeCode,
    ClaudeDesktop,
    AntigravityApp,
    AntigravityCli,
    CodexCli,
    Cursor,
    OpenCode,
    VsCode,
    T3Code,
}

public enum InstallMethod
{
    Unknown,
    Official,
    Aur,
    AppImage,
    Tarball,
}

public enum InstallStatus
{
    Installed,
    UpToDate,
    Skipped,
    Manual,
}

public sealed record McpServerCommand(string Command, IReadOnlyList<string> Args);

public sealed record DetectedHost(
    HostKind Kind,
    string Id,
    string DisplayName,
    bool Found,
    InstallMethod InstallMethod,
    string? BinaryPath,
    string TargetPath,
    string? SecondaryTargetPath,
    string? DetectedBy);

public sealed record HostInstallResult(
    HostKind Kind,
    string Id,
    string DisplayName,
    bool Found,
    InstallMethod InstallMethod,
    InstallStatus Status,
    string? Path,
    string? BackupPath,
    string? Detail);

public sealed record SystemPaths(
    IReadOnlyList<string> PathDirs,
    IReadOnlyList<string> ApplicationDirs,
    string OptDir,
    string UsrBinDir,
    string UsrLocalBinDir,
    string UsrLibDir,
    string UsrShareDocDir,
    string UsrShareLicensesDir,
    string EtcDir)
{
    public static SystemPaths For(HostEnvironment host)
    {
        var pathDirs = PlatformPaths.SplitPathList(host.Variable("PATH"), host.IsWindows);
        if (host.IsWindows)
        {
            return new SystemPaths(
                pathDirs,
                ApplicationDirs: [],
                OptDir: string.Empty,
                UsrBinDir: string.Empty,
                UsrLocalBinDir: string.Empty,
                UsrLibDir: string.Empty,
                UsrShareDocDir: string.Empty,
                UsrShareLicensesDir: string.Empty,
                EtcDir: string.Empty);
        }

        string[] appDirs =
        [
            "/usr/share/applications",
            "/usr/local/share/applications",
            Path.Combine(host.Home, ".local", "share", "applications"),
        ];
        return new SystemPaths(
            pathDirs,
            appDirs,
            OptDir: "/opt",
            UsrBinDir: "/usr/bin",
            UsrLocalBinDir: "/usr/local/bin",
            UsrLibDir: "/usr/lib",
            UsrShareDocDir: "/usr/share/doc",
            UsrShareLicensesDir: "/usr/share/licenses",
            EtcDir: "/etc");
    }
}

public enum UninstallStatus
{
    Removed,
    NotInstalled,
    Manual,
}

public sealed record UninstallEntry(
    string Target,
    string Path,
    UninstallStatus Status,
    string? BackupPath,
    string? Detail);

public enum CheckStatus
{
    Ok,
    Warn,
    Fail,
    NotFound,
}

public sealed record DoctorItem(
    string Name,
    CheckStatus Status,
    string Detail,
    string? Fix = null);

public sealed record HostDoctorItem(
    string Id,
    string Name,
    bool Found,
    InstallMethod InstallMethod,
    CheckStatus Status,
    bool Registered,
    bool UpToDate,
    bool? McpOk,
    string? Path,
    string Detail,
    string? Fix = null);

public sealed record DoctorReport(
    IReadOnlyList<HostDoctorItem> Hosts,
    IReadOnlyList<DoctorItem> Paths,
    IReadOnlyList<DoctorItem> Prerequisites,
    DoctorItem? Link = null,
    IReadOnlyList<DoctorItem>? ModelRouting = null)
{
    public bool Ok =>
        Hosts.All(h => h.Status != CheckStatus.Fail) &&
        Paths.All(p => p.Status != CheckStatus.Fail) &&
        Prerequisites.All(p => p.Status != CheckStatus.Fail) &&
        (Link is null || Link.Status != CheckStatus.Fail) &&
        (ModelRouting is null || ModelRouting.All(m => m.Status != CheckStatus.Fail));
}
