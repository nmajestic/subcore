using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

/// <summary>Detects installed AI hosts and their install methods using filesystem, PATH, and desktop entries only.</summary>
public static class HostDetector
{
    public static IReadOnlyList<DetectedHost> DetectAll(
        HostEnvironment host,
        SubcoreConfig config,
        SystemPaths? system = null)
    {
        var sys = system ?? SystemPaths.For(host);
        return
        [
            DetectClaudeCode(host, config, sys),
            DetectClaudeDesktop(host, config, sys),
            DetectAntigravityApp(host, config, sys),
            DetectAntigravityCli(host, config, sys),
        ];
    }

    private static DetectedHost DetectClaudeCode(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.ClaudeCode;
        var target = ResolveOverride(host, ovr?.PluginDir)
            ?? Path.Combine(host.Home, ".claude", "skills", "subcore");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        var binary = overrideBin ?? FindCommand(
            "claude",
            [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir]);

        var versionsDir = Path.Combine(host.Home, ".local", "share", "claude", "versions");
        var hasVersions = Directory.Exists(versionsDir) && Directory.EnumerateFileSystemEntries(versionsDir).Any();
        var claudeDir = Path.Combine(host.Home, ".claude");
        var claudeJson = Path.Combine(host.Home, ".claude.json");
        var desktop = FindDesktopEntry(sys.ApplicationDirs, name =>
            name.StartsWith("claude-code", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase));

        string? detectedBy = ovr?.Binary is not null || ovr?.PluginDir is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : hasVersions ? $"versions ({versionsDir})"
            : Directory.Exists(claudeDir) ? $"directory ({claudeDir})"
            : File.Exists(claudeJson) ? $"state file ({claudeJson})"
            : desktop is not null ? $"desktop entry ({desktop})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyClaudeCode(host, sys, binary, hasVersions)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.ClaudeCode,
            "claude-code",
            "Claude Code",
            found,
            method,
            binary,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static InstallMethod ClassifyClaudeCode(
        HostEnvironment host,
        SystemPaths sys,
        string? binary,
        bool hasVersions)
    {
        if (binary is not null)
        {
            var resolved = ResolveSymlink(binary);
            if (IsUnderDir(resolved, Path.Combine(host.Home, ".local", "share", "claude")) ||
                IsUnderDir(resolved, Path.Combine(host.Home, ".local", "bin")) ||
                IsUnderDir(resolved, sys.UsrBinDir) ||
                IsUnderDir(resolved, sys.UsrLocalBinDir) ||
                ContainsAny(resolved, "node_modules", ".npm", "pnpm", "nvm"))
            {
                return InstallMethod.Official;
            }

            if (IsUnderDir(resolved, sys.OptDir))
            {
                return HasMatchingEntry(sys.UsrShareLicensesDir, "claude-code*")
                    ? InstallMethod.Aur
                    : InstallMethod.Tarball;
            }
        }

        if (hasVersions)
            return InstallMethod.Official;

        return InstallMethod.Unknown;
    }

    private static DetectedHost DetectClaudeDesktop(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.ClaudeDesktop;
        var target = ResolveOverride(host, ovr?.ConfigFile)
            ?? Path.Combine(host.ConfigHome, "Claude", "claude_desktop_config.json");
        var secondary = ResolveOverride(host, ovr?.PluginDir ?? config.Hosts?.ClaudeCode?.PluginDir)
            ?? Path.Combine(host.Home, ".claude", "skills", "subcore");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string[] searchDirs = [.. sys.PathDirs, sys.UsrBinDir, sys.UsrLocalBinDir, Path.Combine(host.Home, ".local", "bin")];
        var binary = overrideBin
            ?? FindCommand("claude-desktop", searchDirs)
            ?? FindCommand("claude-desktop-native", searchDirs)
            ?? FindCommand("claude-desktop-app", searchDirs);

        var desktop = FindDesktopEntry(sys.ApplicationDirs, name =>
            (name.StartsWith("claude-desktop", StringComparison.OrdinalIgnoreCase) &&
             name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(name, "claude.desktop", StringComparison.OrdinalIgnoreCase));

        string[] installDirs =
        [
            Path.Combine(sys.OptDir, "claude-desktop"),
            Path.Combine(sys.OptDir, "Claude"),
            Path.Combine(sys.UsrLibDir, "claude-desktop"),
            Path.Combine(host.Home, ".local", "share", "claude-desktop"),
            Path.Combine(host.Home, ".local", "opt", "claude-desktop"),
        ];
        var installDir = installDirs.FirstOrDefault(Directory.Exists);

        var appImage = FindAppImage(host, sys, "claude");
        var configDir = Path.GetDirectoryName(target);
        var hasConfigDir = !string.IsNullOrEmpty(configDir) && Directory.Exists(configDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.ConfigFile is not null || ovr?.PluginDir is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : desktop is not null ? $"desktop entry ({desktop})"
            : installDir is not null ? $"install dir ({installDir})"
            : appImage is not null ? $"AppImage ({appImage})"
            : hasConfigDir ? $"config dir ({configDir})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyClaudeDesktop(host, sys, binary, desktop, installDir, appImage)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.ClaudeDesktop,
            "claude-desktop",
            "Claude Desktop",
            found,
            method,
            binary ?? appImage,
            target,
            secondary,
            detectedBy);
    }

    private static InstallMethod ClassifyClaudeDesktop(
        HostEnvironment host,
        SystemPaths sys,
        string? binary,
        string? desktop,
        string? installDir,
        string? appImage)
    {
        var resolvedBin = binary is not null ? ResolveSymlink(binary) : null;
        var desktopExec = desktop is not null ? ReadDesktopExec(desktop) : null;

        if (appImage is not null ||
            (resolvedBin is not null && resolvedBin.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) ||
            (desktopExec is not null && desktopExec.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)))
        {
            return InstallMethod.AppImage;
        }

        var usrLibDir = Path.Combine(sys.UsrLibDir, "claude-desktop");
        if (Directory.Exists(Path.Combine(sys.UsrShareDocDir, "claude-desktop")) ||
            (Directory.Exists(usrLibDir) && File.Exists(Path.Combine(sys.EtcDir, "debian_version"))))
        {
            return InstallMethod.Official;
        }

        if (Directory.Exists(Path.Combine(sys.OptDir, "claude-desktop")) ||
            HasMatchingEntry(sys.UsrShareLicensesDir, "claude-desktop*") ||
            (Directory.Exists(usrLibDir) && File.Exists(Path.Combine(sys.EtcDir, "arch-release"))))
        {
            return InstallMethod.Aur;
        }

        var localDir = Path.Combine(host.Home, ".local");
        var appsDir = Path.Combine(host.Home, "Applications");
        foreach (var path in new[] { resolvedBin, desktopExec, installDir })
        {
            if (path is null)
                continue;
            if (IsUnderDir(path, localDir) || IsUnderDir(path, appsDir) || IsUnderDir(path, sys.OptDir))
                return InstallMethod.Tarball;
        }

        return InstallMethod.Unknown;
    }

    private static DetectedHost DetectAntigravityApp(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.AntigravityApp;
        var target = ResolveOverride(host, ovr?.PluginDir)
            ?? Path.Combine(host.Home, ".gemini", "config", "plugins", "subcore");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        var binary = overrideBin ?? FindCommand(
            "antigravity",
            [.. sys.PathDirs, sys.UsrBinDir, sys.UsrLocalBinDir, Path.Combine(host.Home, ".local", "bin")]);

        var desktop = FindDesktopEntry(sys.ApplicationDirs, name =>
            name.Contains("antigravity", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase));

        var appDirBin = FindAntigravityAppDirBinary(host, sys);
        var appImage = FindAppImage(host, sys, "antigravity");

        var appConfigDir = Path.Combine(host.ConfigHome, "Antigravity");
        var hasAppConfigProfile = Directory.Exists(appConfigDir) &&
            (Directory.Exists(Path.Combine(appConfigDir, "User")) ||
             File.Exists(Path.Combine(appConfigDir, "Preferences")) ||
             File.Exists(Path.Combine(appConfigDir, "Local State")));

        var geminiAppDir = Path.Combine(host.Home, ".gemini", "antigravity");
        var hasGeminiAppDir = Directory.Exists(geminiAppDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.PluginDir is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : desktop is not null ? $"desktop entry ({desktop})"
            : appDirBin is not null ? $"app dir ({appDirBin})"
            : appImage is not null ? $"AppImage ({appImage})"
            : hasAppConfigProfile ? $"profile dir ({appConfigDir})"
            : hasGeminiAppDir ? $"state dir ({geminiAppDir})"
            : null;

        var found = detectedBy is not null;
        var effectiveBin = binary ?? appDirBin ?? appImage;
        var method = found
            ? ClassifyAntigravityApp(host, sys, effectiveBin, desktop, appImage)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.AntigravityApp,
            "antigravity-app",
            "Antigravity App",
            found,
            method,
            effectiveBin,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static InstallMethod ClassifyAntigravityApp(
        HostEnvironment host,
        SystemPaths sys,
        string? binary,
        string? desktop,
        string? appImage)
    {
        var resolvedBin = binary is not null ? ResolveSymlink(binary) : null;
        var desktopExec = desktop is not null ? ReadDesktopExec(desktop) : null;

        if (appImage is not null ||
            (resolvedBin is not null && resolvedBin.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) ||
            (desktopExec is not null && desktopExec.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)))
        {
            return InstallMethod.AppImage;
        }

        if (HasMatchingEntry(sys.UsrShareLicensesDir, "antigravity*") ||
            HasMatchingEntry(sys.UsrShareLicensesDir, "google-antigravity*"))
        {
            return InstallMethod.Aur;
        }

        var isArch = File.Exists(Path.Combine(sys.EtcDir, "arch-release"));
        var optAntigravity = Path.Combine(sys.OptDir, "antigravity");
        var pointsToOptAntigravity =
            (resolvedBin is not null && IsUnderOrStartsWith(resolvedBin, optAntigravity)) ||
            (desktopExec is not null && IsUnderOrStartsWith(desktopExec, optAntigravity));
        var hasSystemDesktop = sys.ApplicationDirs.Count > 0 &&
            FindDesktopEntry([sys.ApplicationDirs[0]], name =>
                name.StartsWith("antigravity", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) is not null;

        if (isArch && pointsToOptAntigravity && hasSystemDesktop)
            return InstallMethod.Aur;

        var localDir = Path.Combine(host.Home, ".local");
        var appsDir = Path.Combine(host.Home, "Applications");
        foreach (var path in new[] { resolvedBin, desktopExec })
        {
            if (path is null)
                continue;
            if (IsUnderDir(path, sys.OptDir) || IsUnderDir(path, localDir) || IsUnderDir(path, appsDir))
                return InstallMethod.Tarball;
        }

        if (resolvedBin is not null && IsUnderDir(resolvedBin, sys.UsrBinDir))
            return InstallMethod.Official;

        return InstallMethod.Unknown;
    }

    private static DetectedHost DetectAntigravityCli(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.AntigravityCli;
        var target = ResolveOverride(host, ovr?.PluginDir)
            ?? Path.Combine(host.Home, ".gemini", "config", "plugins", "subcore");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        var binary = overrideBin ?? FindCommand(
            "agy",
            [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir]);

        var cliDir = Path.Combine(host.Home, ".gemini", "antigravity-cli");
        var hasCliDir = Directory.Exists(cliDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.PluginDir is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : hasCliDir ? $"state dir ({cliDir})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyAntigravityCli(host, sys, binary)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.AntigravityCli,
            "antigravity-cli",
            "Antigravity CLI",
            found,
            method,
            binary,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static InstallMethod ClassifyAntigravityCli(HostEnvironment host, SystemPaths sys, string? binary)
    {
        var resolved = binary is not null ? ResolveSymlink(binary) : null;
        if (resolved is not null && IsUnderDir(resolved, Path.Combine(host.Home, ".local", "bin")))
            return InstallMethod.Official;

        if (HasMatchingEntry(sys.UsrShareLicensesDir, "antigravity-cli*") ||
            HasMatchingEntry(sys.UsrShareLicensesDir, "agy*"))
        {
            return InstallMethod.Aur;
        }

        if (resolved is not null &&
            (IsUnderDir(resolved, sys.OptDir) || IsUnderDir(resolved, Path.Combine(host.Home, ".local", "opt"))))
        {
            return InstallMethod.Tarball;
        }

        if (resolved is not null && IsUnderDir(resolved, sys.UsrBinDir))
        {
            return File.Exists(Path.Combine(sys.EtcDir, "arch-release"))
                ? InstallMethod.Aur
                : InstallMethod.Official;
        }

        return InstallMethod.Unknown;
    }

    private static string? ResolveOverride(HostEnvironment host, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var configDir = Path.GetDirectoryName(SubcoreConfig.FilePath(host)) ?? host.ConfigHome;
        return host.FullPath(value, configDir);
    }

    private static string? FindCommand(string name, IEnumerable<string> dirs)
    {
        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        return null;
    }

    private static string? FindDesktopEntry(IEnumerable<string> appDirs, Func<string, bool> matchFileName)
    {
        foreach (var dir in appDirs)
        {
            if (!Directory.Exists(dir))
                continue;

            foreach (var file in Directory.EnumerateFiles(dir, "*.desktop").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (matchFileName(Path.GetFileName(file)))
                    return file;
            }
        }

        return null;
    }

    private static string? ReadDesktopExec(string desktopPath)
    {
        try
        {
            foreach (var line in File.ReadLines(desktopPath))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("Exec=", StringComparison.Ordinal))
                    continue;

                var value = trimmed["Exec=".Length..].Trim();
                if (value.StartsWith('"'))
                {
                    var end = value.IndexOf('"', 1);
                    return end > 1 ? value[1..end] : null;
                }

                var space = value.IndexOfAny([' ', '\t']);
                return space > 0 ? value[..space] : value;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string? FindAntigravityAppDirBinary(HostEnvironment host, SystemPaths sys)
    {
        List<string> dirs =
        [
            Path.Combine(sys.OptDir, "antigravity"),
            Path.Combine(sys.OptDir, "Antigravity"),
            Path.Combine(sys.OptDir, "antigravity-ide"),
            Path.Combine(sys.OptDir, "google-antigravity"),
            Path.Combine(host.Home, ".local", "opt", "antigravity"),
            Path.Combine(host.Home, ".local", "share", "antigravity"),
            Path.Combine(host.Home, ".local", "share", "Antigravity"),
        ];

        var userApps = Path.Combine(host.Home, "Applications");
        if (Directory.Exists(userApps))
        {
            foreach (var entry in Directory.EnumerateDirectories(userApps, "Antigravity*").OrderBy(d => d, StringComparer.Ordinal))
                dirs.Add(entry);
        }

        foreach (var dir in dirs)
        {
            var direct = Path.Combine(dir, "antigravity");
            if (File.Exists(direct))
                return direct;

            var nested = Path.Combine(dir, "bin", "antigravity");
            if (File.Exists(nested))
                return nested;
        }

        return null;
    }

    private static string? FindAppImage(HostEnvironment host, SystemPaths sys, string keyword)
    {
        string[] searchDirs =
        [
            Path.Combine(host.Home, "Applications"),
            Path.Combine(host.Home, ".local", "bin"),
            sys.OptDir,
        ];

        foreach (var dir in searchDirs)
        {
            if (!Directory.Exists(dir))
                continue;

            foreach (var file in Directory.EnumerateFiles(dir).OrderBy(f => f, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(file);
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
        }

        return null;
    }

    private static bool HasMatchingEntry(string dir, string pattern)
    {
        if (!Directory.Exists(dir))
            return false;
        return Directory.EnumerateFileSystemEntries(dir, pattern).Any();
    }

    private static string ResolveSymlink(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        }
        catch (IOException)
        {
            return Path.GetFullPath(path);
        }
        catch (UnauthorizedAccessException)
        {
            return Path.GetFullPath(path);
        }
    }

    private static bool IsUnderDir(string path, string dir)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        return fullPath.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            string.Equals(fullPath, fullDir, StringComparison.Ordinal);
    }

    private static bool IsUnderOrStartsWith(string path, string prefix)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(prefix));
        return fullPath.StartsWith(fullPrefix, StringComparison.Ordinal);
    }

    private static bool ContainsAny(string path, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (path.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
