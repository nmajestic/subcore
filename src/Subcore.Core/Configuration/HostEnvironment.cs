namespace Subcore.Core.Configuration;

public sealed record HostEnvironment(string Home, Func<string, string?> GetVariable)
{
    public static HostEnvironment Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable);

    public bool IsWindows { get; init; } = OperatingSystem.IsWindows();

    public string? Variable(string name) => GetVariable(name) is { Length: > 0 } value ? value : null;

    public string AppData => EnvPath("APPDATA") ?? Path.Combine(Home, "AppData", "Roaming");

    public string LocalAppData => EnvPath("LOCALAPPDATA") ?? Path.Combine(Home, "AppData", "Local");

    public string ConfigHome => IsWindows ? AppData : XdgFolder("XDG_CONFIG_HOME", ".config");

    public string CacheHome => IsWindows
        ? Path.Combine(LocalAppData, "subcore", "cache")
        : XdgFolder("XDG_CACHE_HOME", ".cache");

    public string RuntimeDir => IsWindows
        ? Path.Combine(LocalAppData, "subcore", "run")
        : Variable("XDG_RUNTIME_DIR") is { } dir && Path.IsPathRooted(dir)
            ? dir
            : Path.Combine(Path.GetTempPath(), $"subcore-runtime-{Environment.UserName}");

    public string SubcoreConfigDir => Path.Combine(ConfigHome, "subcore");

    public string SubcoreCacheDir => IsWindows ? CacheHome : Path.Combine(CacheHome, "subcore");

    public string SubcoreRuntimeDir => IsWindows ? RuntimeDir : Path.Combine(RuntimeDir, "subcore");

    public string FullPath(string path, string baseDir)
    {
        if (path == "~")
            return Home;
        if (path.StartsWith("~/", StringComparison.Ordinal) || (IsWindows && path.StartsWith("~\\", StringComparison.Ordinal)))
            path = Path.Combine(Home, path[2..]);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, baseDir));
    }

    internal static bool IsRootedPath(string path, bool isWindows)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        if (Path.IsPathRooted(path))
            return true;
        if (!isWindows)
            return false;
        return (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
            || (path.Length >= 2 && path[0] == '\\' && path[1] == '\\');
    }

    private string? EnvPath(string variable) =>
        Variable(variable) is { } dir && IsRootedPath(dir, IsWindows) ? dir : null;

    // The XDG spec says to ignore relative values.
    private string XdgFolder(string variable, string standard) =>
        Variable(variable) is { } dir && Path.IsPathRooted(dir) ? dir : Path.Combine(Home, standard);
}
