namespace Subcore.Core.Configuration;

/// <summary>The home folder and environment variables Subcore reads, so tests can replace both.</summary>
public sealed record HostEnvironment(string Home, Func<string, string?> GetVariable)
{
    public static HostEnvironment Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable);

    /// <summary>The value of a variable, or null when it is unset or empty.</summary>
    public string? Variable(string name) => GetVariable(name) is { Length: > 0 } value ? value : null;

    /// <summary><c>$XDG_CONFIG_HOME</c>, or <c>~/.config</c>. The XDG spec says to ignore relative values.</summary>
    public string ConfigHome =>
        Variable("XDG_CONFIG_HOME") is { } dir && Path.IsPathRooted(dir) ? dir : Path.Combine(Home, ".config");

    /// <summary>Expands a leading <c>~</c> and makes the path absolute, relative to <paramref name="baseDir"/>.</summary>
    public string FullPath(string path, string baseDir)
    {
        if (path == "~")
            return Home;
        if (path.StartsWith("~/", StringComparison.Ordinal))
            path = Path.Combine(Home, path[2..]);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, baseDir));
    }
}
