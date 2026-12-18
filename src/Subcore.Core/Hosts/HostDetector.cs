using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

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
            DetectCodexCli(host, config, sys),
            DetectCursor(host, config, sys),
            DetectOpenCode(host, config, sys),
            DetectVsCode(host, config, sys),
            DetectT3Code(host, config, sys),
        ];
    }

    private static DetectedHost DetectClaudeCode(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.ClaudeCode;
        var target = ResolveOverride(host, ovr?.PluginDir)
            ?? Path.Combine(host.Home, ".claude", "skills", "subcore");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string[] searchDirs = host.IsWindows
            ? [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), Path.Combine(host.AppData, "npm"), Path.Combine(host.LocalAppData, "Programs", "claude")]
            : [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir];
        var binary = overrideBin ?? PlatformPaths.FindCommand("claude", searchDirs, host);

        var versionsDir = Path.Combine(host.Home, ".local", "share", "claude", "versions");
        var hasVersions = Directory.Exists(versionsDir) && Directory.EnumerateFileSystemEntries(versionsDir).Any();
        var claudeDir = Path.Combine(host.Home, ".claude");
        var claudeJson = Path.Combine(host.Home, ".claude.json");
        var desktop = host.IsWindows
            ? null
            : FindDesktopEntry(sys.ApplicationDirs, name =>
                name.StartsWith("claude-code", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase));

        string? detectedBy = ovr?.Binary is not null || ovr?.PluginDir is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : hasVersions ? $"versions ({versionsDir})"
            : Directory.Exists(claudeDir) && HasStandaloneClaudeState(claudeDir, host.IsWindows) ? $"directory ({claudeDir})"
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
            if (host.IsWindows)
                return InstallMethod.Official;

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
        string[] installDirs = host.IsWindows
            ? [
                Path.Combine(host.LocalAppData, "AnthropicClaude"),
                Path.Combine(host.LocalAppData, "Programs", "Claude"),
                Path.Combine(WindowsProgramFiles(host), "Claude"),
            ]
            : [
                Path.Combine(sys.OptDir, "claude-desktop"),
                Path.Combine(sys.OptDir, "Claude"),
                Path.Combine(sys.UsrLibDir, "claude-desktop"),
                Path.Combine(host.Home, ".local", "share", "claude-desktop"),
                Path.Combine(host.Home, ".local", "opt", "claude-desktop"),
            ];

        string[] searchDirs = host.IsWindows
            ? [.. sys.PathDirs, .. installDirs]
            : [.. sys.PathDirs, sys.UsrBinDir, sys.UsrLocalBinDir, Path.Combine(host.Home, ".local", "bin")];
        var binary = overrideBin
            ?? PlatformPaths.FindCommand("claude-desktop", searchDirs, host)
            ?? PlatformPaths.FindCommand("claude-desktop-native", searchDirs, host)
            ?? PlatformPaths.FindCommand("claude-desktop-app", searchDirs, host)
            ?? (host.IsWindows ? PlatformPaths.FindCommand("claude", installDirs, host) : null);

        var desktop = host.IsWindows
            ? null
            : FindDesktopEntry(sys.ApplicationDirs, name =>
                (name.StartsWith("claude-desktop", StringComparison.OrdinalIgnoreCase) &&
                 name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(name, "claude.desktop", StringComparison.OrdinalIgnoreCase));

        var installDir = installDirs.FirstOrDefault(Directory.Exists);

        var appImage = host.IsWindows ? null : FindAppImage(host, sys, "claude");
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
        if (host.IsWindows)
            return binary is not null || installDir is not null ? InstallMethod.Official : InstallMethod.Unknown;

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
        string[] searchDirs = host.IsWindows
            ? [.. sys.PathDirs, Path.Combine(host.LocalAppData, "Programs", "Antigravity"), Path.Combine(host.LocalAppData, "Programs", "Antigravity", "bin")]
            : [.. sys.PathDirs, sys.UsrBinDir, sys.UsrLocalBinDir, Path.Combine(host.Home, ".local", "bin")];
        var binary = overrideBin ?? PlatformPaths.FindCommand("antigravity", searchDirs, host);

        var desktop = host.IsWindows
            ? null
            : FindDesktopEntry(sys.ApplicationDirs, name =>
                name.Contains("antigravity", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase));

        var appDirBin = FindAntigravityAppDirBinary(host, sys);
        var appImage = host.IsWindows ? null : FindAppImage(host, sys, "antigravity");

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
        if (host.IsWindows)
            return binary is not null ? InstallMethod.Official : InstallMethod.Unknown;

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
        string[] searchDirs = host.IsWindows
            ? [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), Path.Combine(host.AppData, "npm"), Path.Combine(host.LocalAppData, "Programs", "agy")]
            : [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir];
        var binary = overrideBin ?? PlatformPaths.FindCommand("agy", searchDirs, host);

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
        if (host.IsWindows)
            return binary is not null ? InstallMethod.Official : InstallMethod.Unknown;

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

    private static DetectedHost DetectCodexCli(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.CodexCli;
        var target = ResolveOverride(host, ovr?.ConfigFile)
            ?? Path.Combine(host.Home, ".codex", "config.toml");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string[] searchDirs = host.IsWindows
            ? [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), Path.Combine(host.AppData, "npm")]
            : [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir];
        var binary = overrideBin ?? PlatformPaths.FindCommand("codex", searchDirs, host);

        var codexDir = Path.Combine(host.Home, ".codex");
        var hasCodexDir = Directory.Exists(codexDir) && HasStandaloneCodexState(codexDir, host.IsWindows);

        string? detectedBy = ovr?.Binary is not null || ovr?.ConfigFile is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : hasCodexDir ? $"directory ({codexDir})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyCliBinary(host, sys, binary, "codex*")
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.CodexCli,
            "codex-cli",
            "Codex CLI",
            found,
            method,
            binary,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static DetectedHost DetectCursor(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.Cursor;
        var target = ResolveOverride(host, ovr?.ConfigFile)
            ?? Path.Combine(host.Home, ".cursor", "mcp.json");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string[] searchDirs = host.IsWindows
            ? [
                .. sys.PathDirs,
                Path.Combine(host.LocalAppData, "Programs", "cursor", "resources", "app", "bin"),
                Path.Combine(host.LocalAppData, "Programs", "cursor"),
                Path.Combine(WindowsProgramFiles(host), "cursor", "resources", "app", "bin"),
            ]
            : [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir];
        var binary = overrideBin ?? PlatformPaths.FindCommand("cursor", searchDirs, host);

        var desktop = host.IsWindows
            ? null
            : FindDesktopEntry(sys.ApplicationDirs, name =>
                string.Equals(name, "cursor.desktop", StringComparison.OrdinalIgnoreCase) ||
                (name.StartsWith("cursor-", StringComparison.OrdinalIgnoreCase) &&
                 name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)));

        var appImage = host.IsWindows ? null : FindAppImage(host, sys, "cursor");
        var cursorDir = Path.Combine(host.Home, ".cursor");
        var hasCursorDir = Directory.Exists(cursorDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.ConfigFile is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : desktop is not null ? $"desktop entry ({desktop})"
            : appImage is not null ? $"AppImage ({appImage})"
            : hasCursorDir ? $"directory ({cursorDir})"
            : null;

        var found = detectedBy is not null;
        var effectiveBin = binary ?? appImage;
        var method = found
            ? ClassifyCursor(host, sys, effectiveBin, desktop, appImage)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.Cursor,
            "cursor",
            "Cursor",
            found,
            method,
            effectiveBin,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static InstallMethod ClassifyCursor(
        HostEnvironment host,
        SystemPaths sys,
        string? binary,
        string? desktop,
        string? appImage)
    {
        if (host.IsWindows)
            return binary is not null ? InstallMethod.Official : InstallMethod.Unknown;

        var resolvedBin = binary is not null ? ResolveSymlink(binary) : null;
        var desktopExec = desktop is not null ? ReadDesktopExec(desktop) : null;

        if (appImage is not null ||
            (resolvedBin is not null && resolvedBin.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) ||
            (desktopExec is not null && desktopExec.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)))
        {
            return InstallMethod.AppImage;
        }

        if (HasMatchingEntry(sys.UsrShareLicensesDir, "cursor*"))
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

        if (resolvedBin is not null && (IsUnderDir(resolvedBin, sys.UsrBinDir) || IsUnderDir(resolvedBin, sys.UsrLocalBinDir)))
            return InstallMethod.Official;

        return InstallMethod.Unknown;
    }

    private static DetectedHost DetectOpenCode(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.OpenCode;
        var target = ResolveOverride(host, ovr?.ConfigFile)
            ?? Path.Combine(host.ConfigHome, "opencode", "opencode.json");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string[] searchDirs = host.IsWindows
            ? [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), Path.Combine(host.Home, ".opencode", "bin"), Path.Combine(host.AppData, "npm")]
            : [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), Path.Combine(host.Home, ".opencode", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir];
        var binary = overrideBin ?? PlatformPaths.FindCommand("opencode", searchDirs, host);

        var configDir = Path.Combine(host.ConfigHome, "opencode");
        var hasConfigDir = Directory.Exists(configDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.ConfigFile is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : hasConfigDir ? $"config dir ({configDir})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyOpenCode(host, sys, binary)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.OpenCode,
            "opencode",
            "OpenCode",
            found,
            method,
            binary,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static InstallMethod ClassifyOpenCode(HostEnvironment host, SystemPaths sys, string? binary)
    {
        if (binary is not null)
        {
            var resolved = ResolveSymlink(binary);
            if (IsUnderDir(resolved, Path.Combine(host.Home, ".opencode")))
                return InstallMethod.Official;
        }

        return ClassifyCliBinary(host, sys, binary, "opencode*");
    }

    private static DetectedHost DetectVsCode(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.VsCode;
        var target = ResolveOverride(host, ovr?.ConfigFile)
            ?? Path.Combine(host.ConfigHome, "Code", "User", "mcp.json");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string[] searchDirs = host.IsWindows
            ? [
                .. sys.PathDirs,
                Path.Combine(host.LocalAppData, "Programs", "Microsoft VS Code", "bin"),
                Path.Combine(WindowsProgramFiles(host), "Microsoft VS Code", "bin"),
                Path.Combine(host.LocalAppData, "Programs", "Microsoft VS Code Insiders", "bin"),
            ]
            : [.. sys.PathDirs, Path.Combine(host.Home, ".local", "bin"), sys.UsrLocalBinDir, sys.UsrBinDir];
        var binary = overrideBin
            ?? PlatformPaths.FindCommand("code", searchDirs, host)
            ?? PlatformPaths.FindCommand("code-insiders", searchDirs, host);

        var desktop = host.IsWindows
            ? null
            : FindDesktopEntry(sys.ApplicationDirs, name =>
                string.Equals(name, "code.desktop", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "code-insiders.desktop", StringComparison.OrdinalIgnoreCase) ||
                (name.StartsWith("visual-studio-code", StringComparison.OrdinalIgnoreCase) &&
                 name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)));

        var userDir = Path.Combine(host.ConfigHome, "Code", "User");
        var hasUserDir = Directory.Exists(userDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.ConfigFile is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : desktop is not null ? $"desktop entry ({desktop})"
            : hasUserDir ? $"config dir ({userDir})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyVsCode(host, sys, binary, desktop)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.VsCode,
            "vscode",
            "VS Code",
            found,
            method,
            binary,
            target,
            SecondaryTargetPath: null,
            detectedBy);
    }

    private static InstallMethod ClassifyVsCode(
        HostEnvironment host,
        SystemPaths sys,
        string? binary,
        string? desktop)
    {
        if (host.IsWindows)
            return binary is not null ? InstallMethod.Official : InstallMethod.Unknown;

        if (HasMatchingEntry(sys.UsrShareLicensesDir, "visual-studio-code*"))
            return InstallMethod.Aur;

        var resolvedBin = binary is not null ? ResolveSymlink(binary) : null;
        var desktopExec = desktop is not null ? ReadDesktopExec(desktop) : null;

        if (resolvedBin is not null &&
            (IsUnderDir(resolvedBin, sys.UsrBinDir) ||
             IsUnderDir(resolvedBin, sys.UsrLocalBinDir) ||
             IsUnderDir(resolvedBin, Path.Combine(sys.UsrLibDir, "code")) ||
             resolvedBin.StartsWith("/usr/share/code", StringComparison.Ordinal)))
        {
            return InstallMethod.Official;
        }

        var localDir = Path.Combine(host.Home, ".local");
        foreach (var path in new[] { resolvedBin, desktopExec })
        {
            if (path is null)
                continue;
            if (IsUnderDir(path, sys.OptDir) || IsUnderDir(path, localDir))
                return InstallMethod.Tarball;
        }

        return InstallMethod.Unknown;
    }

    private static DetectedHost DetectT3Code(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        var ovr = config.Hosts?.T3Code;
        var t3BaseDir = T3CodeSettings.ResolveBaseDir(host);

        var target = ResolveOverride(host, ovr?.ConfigFile)
            ?? Path.Combine(t3BaseDir, "userdata", "settings.json");
        var secondary = ResolveOverride(host, ovr?.PluginDir)
            ?? Path.Combine(host.Home, ".agents", "skills", "subcore");

        var overrideBin = ResolveOverride(host, ovr?.Binary);
        string? binary;
        string? installDir = null;
        if (host.IsWindows)
        {
            string[] winInstallDirs =
            [
                Path.Combine(host.LocalAppData, "Programs", "T3 Code"),
                Path.Combine(host.LocalAppData, "Programs", "T3Code"),
                Path.Combine(host.LocalAppData, "T3Code"),
                Path.Combine(WindowsProgramFiles(host), "T3 Code"),
            ];
            string[] winSearchDirs =
            [
                .. sys.PathDirs,
                Path.Combine(t3BaseDir, "bin"),
                Path.Combine(host.Home, ".local", "bin"),
                .. winInstallDirs,
            ];
            binary = overrideBin
                ?? PlatformPaths.FindCommand("t3", winSearchDirs, host)
                ?? PlatformPaths.FindCommand("t3code", winSearchDirs, host);
            installDir = winInstallDirs.FirstOrDefault(Directory.Exists);
        }
        else
        {
            string[] t3SearchDirs =
            [
                .. sys.PathDirs,
                Path.Combine(host.Home, ".local", "bin"),
                Path.Combine(t3BaseDir, "bin"),
                Path.Combine(host.Home, ".t3", "bin"),
                sys.UsrLocalBinDir,
                sys.UsrBinDir,
            ];
            string[] t3CodeSearchDirs =
            [
                .. sys.PathDirs,
                sys.UsrBinDir,
                Path.Combine(sys.OptDir, "t3code-bin"),
                sys.UsrLocalBinDir,
                Path.Combine(host.Home, ".local", "bin"),
            ];
            binary = overrideBin
                ?? PlatformPaths.FindCommand("t3", t3SearchDirs, host)
                ?? PlatformPaths.FindCommand("t3code", t3CodeSearchDirs, host);
        }

        var desktop = host.IsWindows
            ? null
            : FindDesktopEntry(sys.ApplicationDirs, name =>
                string.Equals(name, "t3code.desktop", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "com.t3tools.T3Code.desktop", StringComparison.OrdinalIgnoreCase));

        var appImage = host.IsWindows ? null : FindAppImage(host, sys, "t3code");
        var userdataDir = Path.Combine(t3BaseDir, "userdata");
        var hasStateDir = Directory.Exists(userdataDir);

        string? detectedBy = ovr?.Binary is not null || ovr?.ConfigFile is not null || ovr?.PluginDir is not null ? "config override"
            : binary is not null ? $"binary ({binary})"
            : desktop is not null ? $"desktop entry ({desktop})"
            : installDir is not null ? $"install dir ({installDir})"
            : appImage is not null ? $"AppImage ({appImage})"
            : hasStateDir ? $"state dir ({userdataDir})"
            : null;

        var found = detectedBy is not null;
        var method = found
            ? ClassifyT3Code(host, sys, t3BaseDir, binary, desktop, installDir, appImage)
            : InstallMethod.Unknown;

        return new DetectedHost(
            HostKind.T3Code,
            "t3-code",
            "T3 Code",
            found,
            method,
            binary ?? appImage,
            target,
            secondary,
            detectedBy);
    }

    private static InstallMethod ClassifyT3Code(
        HostEnvironment host,
        SystemPaths sys,
        string t3BaseDir,
        string? binary,
        string? desktop,
        string? installDir,
        string? appImage)
    {
        if (host.IsWindows)
            return binary is not null || installDir is not null ? InstallMethod.Official : InstallMethod.Unknown;

        var resolvedBin = binary is not null ? ResolveSymlink(binary) : null;
        var desktopExec = desktop is not null ? ReadDesktopExec(desktop) : null;

        if (appImage is not null ||
            (resolvedBin is not null && resolvedBin.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) ||
            (desktopExec is not null && desktopExec.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)))
        {
            return InstallMethod.AppImage;
        }

        var optT3CodeBin = Path.Combine(sys.OptDir, "t3code-bin");
        var isArch = File.Exists(Path.Combine(sys.EtcDir, "arch-release"));
        if (HasMatchingEntry(sys.UsrShareLicensesDir, "t3code*") ||
            Directory.Exists(optT3CodeBin) ||
            (resolvedBin is not null && IsUnderDir(resolvedBin, optT3CodeBin)) ||
            (desktopExec is not null && IsUnderDir(desktopExec, optT3CodeBin)) ||
            (isArch && ((resolvedBin is not null && IsUnderDir(resolvedBin, sys.UsrBinDir)) ||
                        (desktopExec is not null && IsUnderDir(desktopExec, sys.UsrBinDir)))))
        {
            return InstallMethod.Aur;
        }

        if ((resolvedBin is not null &&
             (IsUnderDir(resolvedBin, Path.Combine(host.Home, ".t3", "bin")) ||
              IsUnderDir(resolvedBin, Path.Combine(t3BaseDir, "bin")) ||
              IsUnderDir(resolvedBin, Path.Combine(host.Home, ".local", "bin")) ||
              IsUnderDir(resolvedBin, sys.UsrBinDir) ||
              IsUnderDir(resolvedBin, sys.UsrLocalBinDir))) ||
            (desktopExec is not null &&
             (IsUnderDir(desktopExec, sys.UsrBinDir) ||
              IsUnderDir(desktopExec, sys.UsrLocalBinDir))))
        {
            return InstallMethod.Official;
        }

        var localDir = Path.Combine(host.Home, ".local");
        var appsDir = Path.Combine(host.Home, "Applications");
        foreach (var path in new[] { resolvedBin, desktopExec })
        {
            if (path is null)
                continue;
            if (IsUnderDir(path, sys.OptDir) || IsUnderDir(path, localDir) || IsUnderDir(path, appsDir))
                return InstallMethod.Tarball;
        }

        return InstallMethod.Unknown;
    }

    private static InstallMethod ClassifyCliBinary(
        HostEnvironment host,
        SystemPaths sys,
        string? binary,
        string licensePattern)
    {
        if (binary is null)
            return InstallMethod.Unknown;

        if (host.IsWindows)
            return InstallMethod.Official;

        var resolved = ResolveSymlink(binary);
        if (HasMatchingEntry(sys.UsrShareLicensesDir, licensePattern))
            return InstallMethod.Aur;

        if (IsUnderDir(resolved, Path.Combine(host.Home, ".local", "bin")) ||
            IsUnderDir(resolved, sys.UsrLocalBinDir) ||
            ContainsAny(resolved, "node_modules", ".npm", "pnpm", "nvm"))
        {
            return InstallMethod.Official;
        }

        if (IsUnderDir(resolved, sys.OptDir) || IsUnderDir(resolved, Path.Combine(host.Home, ".local", "opt")))
            return InstallMethod.Tarball;

        if (IsUnderDir(resolved, sys.UsrBinDir))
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
        try
        {
            return host.FullPath(value, configDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string WindowsProgramFiles(HostEnvironment host) =>
        host.Variable("ProgramFiles") ?? @"C:\Program Files";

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
        if (host.IsWindows)
        {
            string[] winDirs =
            [
                Path.Combine(host.LocalAppData, "Programs", "Antigravity"),
                Path.Combine(host.LocalAppData, "Programs", "Antigravity", "bin"),
                Path.Combine(host.LocalAppData, "Antigravity"),
                Path.Combine(WindowsProgramFiles(host), "Antigravity"),
                Path.Combine(WindowsProgramFiles(host), "Antigravity", "bin"),
            ];
            return PlatformPaths.FindCommand("antigravity", winDirs, host);
        }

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
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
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
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(dir))
            return false;
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.StartsWith(fullDir + Path.DirectorySeparatorChar, comparison) ||
            string.Equals(fullPath, fullDir, comparison);
    }

    private static bool IsUnderOrStartsWith(string path, string prefix)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(prefix))
            return false;
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(prefix));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.StartsWith(fullPrefix, comparison);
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

    private static bool HasStandaloneClaudeState(string claudeDir, bool isWindows)
    {
        try
        {
            var topEntries = Directory.EnumerateFileSystemEntries(claudeDir).ToList();
            if (topEntries.Count == 0)
                return true;

            var nameComparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var entry in topEntries)
            {
                var name = Path.GetFileName(entry);
                if (string.Equals(name, "skills", nameComparison) && Directory.Exists(entry))
                {
                    foreach (var skillEntry in Directory.EnumerateFileSystemEntries(entry))
                    {
                        var skillName = Path.GetFileName(skillEntry);
                        if (!Directory.Exists(skillEntry) ||
                            !skillName.StartsWith("subcore-", nameComparison))
                        {
                            return true;
                        }
                    }

                    continue;
                }

                if (string.Equals(name, "agents", nameComparison) && Directory.Exists(entry))
                {
                    foreach (var agentEntry in Directory.EnumerateFileSystemEntries(entry))
                    {
                        var agentName = Path.GetFileName(agentEntry);
                        if (!File.Exists(agentEntry) ||
                            !agentName.StartsWith("subcore-", nameComparison) ||
                            !agentName.EndsWith(".md", nameComparison))
                        {
                            return true;
                        }
                    }

                    continue;
                }

                return true;
            }

            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasStandaloneCodexState(string codexDir, bool isWindows)
    {
        try
        {
            var topEntries = Directory.EnumerateFileSystemEntries(codexDir).ToList();
            if (topEntries.Count == 0)
                return true;

            var nameComparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (topEntries.Count == 1 &&
                File.Exists(topEntries[0]) &&
                string.Equals(Path.GetFileName(topEntries[0]), "AGENTS.md", nameComparison))
            {
                return !T3CodeBundleSync.IsManagedBlockOnly(topEntries[0]);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
