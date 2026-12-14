using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public enum HostKind
{
    ClaudeCode,
    ClaudeDesktop,
    AntigravityApp,
    AntigravityCli,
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

/// <summary>System-wide directories queried during host detection, injectable for tests.</summary>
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
        var pathEnv = host.Variable("PATH") ?? string.Empty;
        var pathDirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
