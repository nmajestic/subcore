using System.CommandLine;
using Subcore.Core.Configuration;

namespace Subcore.Cli;

/// <summary>Options every command accepts.</summary>
internal static class GlobalOptions
{
    private static readonly Option<string?> GameDir = Folder("--game-dir", "The RimWorld install folder.");
    private static readonly Option<string?> ModsDir = Folder("--mods-dir", "The folder mods are deployed to.");
    private static readonly Option<string?> ProjectsDir = Folder("--projects-dir", "The folder that holds your mod repos.");

    public static void AddTo(RootCommand root)
    {
        root.Options.Add(GameDir);
        root.Options.Add(ModsDir);
        root.Options.Add(ProjectsDir);
    }

    public static PathResolver Paths(ParseResult result)
    {
        return new PathResolver(
            HostEnvironment.Current,
            Config(),
            new PathOverrides(result.GetValue(ProjectsDir), result.GetValue(GameDir), result.GetValue(ModsDir)));
    }

    public static SubcoreConfig Config() => SubcoreConfig.Load(SubcoreConfig.FilePath(HostEnvironment.Current));

    private static Option<string?> Folder(string name, string description)
    {
        return new Option<string?>(name) { Description = description, HelpName = "folder", Recursive = true };
    }
}
