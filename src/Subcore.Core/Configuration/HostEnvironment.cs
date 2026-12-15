namespace Subcore.Core.Configuration;

/// <summary>The home folder and environment variables Subcore reads, so tests can replace both.</summary>
public sealed record HostEnvironment(string Home, Func<string, string?> GetVariable)
{
    public static HostEnvironment Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable);

    /// <summary>Whether Subcore resolves paths using Windows conventions. Defaults to <see cref="OperatingSystem.IsWindows"/>.</summary>
    public bool IsWindows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>The value of a variable, or null when it is unset or empty.</summary>
    public string? Variable(string name) => GetVariable(name) is { Length: > 0 } value ? value : null;

    /// <summary>Windows <c>%APPDATA%</c>, or <c>&lt;Home&gt;\AppData\Roaming</c>.</summary>
    public string AppData => EnvPath("APPDATA") ?? Path.Combine(Home, "AppData", "Roaming");

    /// <summary>Windows <c>%LOCALAPPDATA%</c>, or <c>&lt;Home&gt;\AppData\Local</c>.</summary>
    public string LocalAppData => EnvPath("LOCALAPPDATA") ?? Path.Combine(Home, "AppData", "Local");

    /// <summary><c>%APPDATA%</c> on Windows; <c>$XDG_CONFIG_HOME</c> or <c>~/.config</c> on Linux.</summary>
    public string ConfigHome => IsWindows ? AppData : XdgFolder("XDG_CONFIG_HOME", ".config");

    /// <summary><c>%LOCALAPPDATA%\subcore\cache</c> on Windows; <c>$XDG_CACHE_HOME</c> or <c>~/.cache</c> on Linux.</summary>
    public string CacheHome => IsWindows
        ? Path.Combine(LocalAppData, "subcore", "cache")
        : XdgFolder("XDG_CACHE_HOME", ".cache");

    /// <summary><c>%LOCALAPPDATA%\subcore\run</c> on Windows; <c>$XDG_RUNTIME_DIR</c> or a per-user folder under temp on Linux.</summary>
    public string RuntimeDir => IsWindows
        ? Path.Combine(LocalAppData, "subcore", "run")
        : Variable("XDG_RUNTIME_DIR") is { } dir && Path.IsPathRooted(dir)
            ? dir
            : Path.Combine(Path.GetTempPath(), $"subcore-runtime-{Environment.UserName}");

    /// <summary>Subcore's config directory: <c>%APPDATA%\subcore</c> on Windows; <c>$XDG_CONFIG_HOME/subcore</c> on Linux.</summary>
    public string SubcoreConfigDir => Path.Combine(ConfigHome, "subcore");

    /// <summary>Subcore's cache directory: <c>%LOCALAPPDATA%\subcore\cache</c> on Windows; <c>$XDG_CACHE_HOME/subcore</c> on Linux.</summary>
    public string SubcoreCacheDir => IsWindows ? CacheHome : Path.Combine(CacheHome, "subcore");

    /// <summary>Subcore's runtime directory: <c>%LOCALAPPDATA%\subcore\run</c> on Windows; <c>$XDG_RUNTIME_DIR/subcore</c> on Linux.</summary>
    public string SubcoreRuntimeDir => IsWindows ? RuntimeDir : Path.Combine(RuntimeDir, "subcore");

    /// <summary>Expands a leading <c>~</c> and makes the path absolute, relative to <paramref name="baseDir"/>.</summary>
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
