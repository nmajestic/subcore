using Subcore.Core.Game;

namespace Subcore.Core.Configuration;

/// <summary>Paths given on the command line. They win over everything else.</summary>
public sealed record PathOverrides(string? ProjectsDir = null, string? GameDir = null, string? ModsDir = null);

/// <param name="Source">Where the value came from, in words for the user.</param>
public sealed record ResolvedPath(string Path, string Source);

/// <summary>
/// Finds the folders Subcore works with. Each one comes from the command line, then an
/// environment variable, then the config file, then detection. A value that is set but wrong
/// is an error. It never falls through to the next source, because that would quietly use a
/// folder the user did not ask for.
/// </summary>
public sealed class PathResolver(HostEnvironment host, SubcoreConfig config, PathOverrides overrides)
{
    private readonly string _configFile = SubcoreConfig.FilePath(host);

    internal IReadOnlyList<string> IgnoreProjects => config.IgnoreProjects;

    public ResolvedPath GameDir()
    {
        if (Explicit(overrides.GameDir, "--game-dir", "SUBCORE_GAME_DIR", config.GameDir, "game_dir") is { } chosen)
        {
            GameInstall.Validate(chosen.Path, chosen.Source);
            return chosen;
        }

        return new ResolvedPath(SteamLocator.FindGame(host), "Steam");
    }

    /// <summary>Works without a game install when the mods folder is set explicitly.</summary>
    public ResolvedPath ModsDir()
    {
        if (Explicit(overrides.ModsDir, "--mods-dir", "SUBCORE_MODS_DIR", config.ModsDir, "mods_dir") is { } chosen)
            return RequireFolder(chosen, "mods");

        // Not checked: the game creates this folder when it is missing.
        return new ResolvedPath(Path.Combine(GameDir().Path, "Mods"), "game folder");
    }

    public ResolvedPath ProjectsDir()
    {
        if (Explicit(overrides.ProjectsDir, "--projects-dir", "SUBCORE_PROJECTS_DIR", config.ProjectsDir, "projects_dir") is { } chosen)
            return RequireFolder(chosen, "projects");

        var standard = Path.Combine(host.Home, "Projects");
        return Directory.Exists(standard)
            ? new ResolvedPath(standard, "default")
            : throw new SubcoreException(
                $"No projects folder: {standard} does not exist. Pass --projects-dir, or set projects_dir in {_configFile}.");
    }

    private ResolvedPath? Explicit(string? flagValue, string flag, string variable, string? configValue, string configKey)
    {
        if (flagValue is not null)
            return new ResolvedPath(host.FullPath(flagValue, Environment.CurrentDirectory), flag);
        if (host.Variable(variable) is { } fromVariable)
            return new ResolvedPath(host.FullPath(fromVariable, Environment.CurrentDirectory), variable);
        if (configValue is not null)
            return new ResolvedPath(host.FullPath(configValue, Path.GetDirectoryName(_configFile)!), $"{configKey} in the config file");
        return null;
    }

    private static ResolvedPath RequireFolder(ResolvedPath path, string name)
    {
        return Directory.Exists(path.Path)
            ? path
            : throw new SubcoreException($"The {name} folder {path.Path} (from {path.Source}) does not exist.");
    }
}
