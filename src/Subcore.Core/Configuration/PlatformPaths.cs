namespace Subcore.Core.Configuration;

public static class PlatformPaths
{
    public const string LinuxGameExecutable = "RimWorld";
    public const string WindowsGameExecutable = "RimWorldWin64.exe";

    private static readonly string[] DefaultWindowsPathExtensions = [".EXE", ".CMD", ".BAT", ".COM"];

    public static string RimWorldDataDir(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.IsWindows
            ? Path.Combine(host.Home, "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios")
            : Path.Combine(host.ConfigHome, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios");
    }

    public static string RimWorldModsConfigPath(HostEnvironment host) =>
        Path.Combine(RimWorldDataDir(host), "Config", "ModsConfig.xml");

    public static string RimWorldPrefsPath(HostEnvironment host) =>
        Path.Combine(RimWorldDataDir(host), "Config", "Prefs.xml");

    public static string RimWorldSavesDir(HostEnvironment host) =>
        Path.Combine(RimWorldDataDir(host), "Saves");

    public static string RimWorldPlayerLogPath(HostEnvironment host)
    {
        var dataDir = RimWorldDataDir(host);
        return host.IsWindows
            ? Path.Combine(dataDir, "Player.log")
            : Path.Combine(dataDir, "Logs", "Player.log");
    }

    public static string? FindRimWorldPlayerLog(HostEnvironment host)
    {
        var dataDir = RimWorldDataDir(host);
        string[] candidates = host.IsWindows
            ? [Path.Combine(dataDir, "Player.log"), Path.Combine(dataDir, "Logs", "Player.log")]
            : [Path.Combine(dataDir, "Logs", "Player.log"), Path.Combine(dataDir, "Player.log")];
        return candidates.FirstOrDefault(File.Exists);
    }

    public static IReadOnlyList<string> GameExecutableNames(bool isWindows) =>
        isWindows ? [WindowsGameExecutable, "RimWorld.exe", LinuxGameExecutable] : [LinuxGameExecutable];

    public static string FindGameExecutable(string gameDir, HostEnvironment? host = null)
    {
        var isWindows = host?.IsWindows ?? OperatingSystem.IsWindows();
        var names = GameExecutableNames(isWindows);
        foreach (var name in names)
        {
            var candidate = Path.Combine(gameDir, name);
            if (File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(gameDir, isWindows ? WindowsGameExecutable : LinuxGameExecutable);
    }

    public static string ExecutableName(string baseName, bool isWindows) =>
        isWindows && !baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? baseName + ".exe"
            : baseName;

    public static char PathListSeparator(bool isWindows) => isWindows ? ';' : ':';

    public static IReadOnlyList<string> SplitPathList(string? value, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return value.Split(
            PathListSeparator(isWindows),
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static IReadOnlyList<string> WindowsPathExtensions(HostEnvironment host)
    {
        var raw = host.Variable("PATHEXT");
        if (string.IsNullOrWhiteSpace(raw))
            return DefaultWindowsPathExtensions;

        List<string> extensions = [];
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ext = part.StartsWith('.') ? part : "." + part;
            if (!extensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                extensions.Add(ext);
        }

        return extensions.Count > 0 ? extensions : DefaultWindowsPathExtensions;
    }

    public static string? FindCommand(
        string name,
        IEnumerable<string> searchDirs,
        HostEnvironment host,
        Func<string, bool>? predicate = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var isAcceptable = predicate ?? File.Exists;
        var hasExtension = Path.HasExtension(name);
        IReadOnlyList<string> extensions = host.IsWindows ? WindowsPathExtensions(host) : [];

        foreach (var dir in searchDirs)
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            if (!host.IsWindows)
            {
                var candidate = Path.Combine(dir, name);
                if (isAcceptable(candidate))
                    return Path.GetFullPath(candidate);
                continue;
            }

            if (hasExtension)
            {
                var match = FindFileCaseInsensitive(dir, name, isAcceptable);
                if (match is not null)
                    return Path.GetFullPath(match);
                continue;
            }

            foreach (var ext in extensions)
            {
                var match = FindFileCaseInsensitive(dir, name + ext, isAcceptable);
                if (match is not null)
                    return Path.GetFullPath(match);
            }

            // Also check extensionless shim (e.g. Git Bash wrapper or custom script)
            var bare = FindFileCaseInsensitive(dir, name, isAcceptable);
            if (bare is not null)
                return Path.GetFullPath(bare);
        }

        return null;
    }

    private static string? FindFileCaseInsensitive(string dir, string fileName, Func<string, bool> isAcceptable)
    {
        var lower = Path.Combine(dir, fileName.ToLowerInvariant());
        if (isAcceptable(lower))
            return lower;

        var exact = Path.Combine(dir, fileName);
        if (!string.Equals(exact, lower, StringComparison.Ordinal) && isAcceptable(exact))
            return exact;

        if (!OperatingSystem.IsWindows() && Directory.Exists(dir))
        {
            try
            {
                foreach (var entry in Directory.EnumerateFiles(dir))
                {
                    if (string.Equals(Path.GetFileName(entry), fileName, StringComparison.OrdinalIgnoreCase) &&
                        isAcceptable(entry))
                    {
                        return entry;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }
}
