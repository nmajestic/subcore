namespace Subcore.Core.Configuration;

/// <summary>The home folder and environment variables Subcore reads, so tests can replace both.</summary>
public sealed record HostEnvironment(string Home, Func<string, string?> GetVariable)
{
    public static HostEnvironment Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable);

    /// <summary>The value of a variable, or null when it is unset or empty.</summary>
    public string? Variable(string name) => GetVariable(name) is { Length: > 0 } value ? value : null;

    /// <summary><c>$XDG_CONFIG_HOME</c>, or <c>~/.config</c>.</summary>
    public string ConfigHome => XdgFolder("XDG_CONFIG_HOME", ".config");

    /// <summary><c>$XDG_CACHE_HOME</c>, or <c>~/.cache</c>.</summary>
    public string CacheHome => XdgFolder("XDG_CACHE_HOME", ".cache");

    /// <summary><c>$XDG_RUNTIME_DIR</c>, or a per-user folder under the temp directory.</summary>
    public string RuntimeDir => Variable("XDG_RUNTIME_DIR") is { } dir && Path.IsPathRooted(dir)
        ? dir
        : Path.Combine(Path.GetTempPath(), $"subcore-runtime-{Environment.UserName}");

    /// <summary>Expands a leading <c>~</c> and makes the path absolute, relative to <paramref name="baseDir"/>.</summary>
    public string FullPath(string path, string baseDir)
    {
        if (path == "~")
            return Home;
        if (path.StartsWith("~/", StringComparison.Ordinal))
            path = Path.Combine(Home, path[2..]);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, baseDir));
    }

    // The XDG spec says to ignore relative values.
    private string XdgFolder(string variable, string standard) =>
        Variable(variable) is { } dir && Path.IsPathRooted(dir) ? dir : Path.Combine(Home, standard);
}
