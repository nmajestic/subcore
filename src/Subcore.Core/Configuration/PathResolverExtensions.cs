namespace Subcore.Core.Configuration;

public static class PathResolverExtensions
{
    public static string? TryGameDir(this PathResolver paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            return paths.GameDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    public static string? TryProjectsDir(this PathResolver paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            return paths.ProjectsDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    public static string? TryGameShadersDir(this PathResolver paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var gameDir = paths.TryGameDir();
        if (gameDir is null)
            return null;

        var shaders = Path.Combine(gameDir, "Data", "Core", "Shaders");
        return Directory.Exists(shaders) ? shaders : null;
    }
}
