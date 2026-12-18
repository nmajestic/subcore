using System.CommandLine;
using Subcore.Core.Configuration;

namespace Subcore.Cli;

internal static class GlobalOptions
{
    private static readonly Option<string?> GameDir = Folder("--game-dir", "The RimWorld install folder.");
    private static readonly Option<string?> ModsDir = Folder("--mods-dir", "The folder mods are deployed to.");
    private static readonly Option<string?> ProjectsDir = Folder("--projects-dir", "The folder that holds your mod repos.");

    private static readonly Option<bool> Json =
        new("--json") { Description = "Print the result as one JSON object.", Recursive = true };

    public static void AddTo(RootCommand root)
    {
        root.Options.Add(Json);
        root.Options.Add(GameDir);
        root.Options.Add(ModsDir);
        root.Options.Add(ProjectsDir);
    }

    public static bool WantsJson(ParseResult result) => result.GetValue(Json);

    public static PathOverrides Overrides(ParseResult result) =>
        new(result.GetValue(ProjectsDir), result.GetValue(GameDir), result.GetValue(ModsDir));

    public static (HostEnvironment Host, SubcoreConfig Config, PathOverrides Overrides) ReadEnv(ParseResult result) =>
        (HostEnvironment.Current, Config(), Overrides(result));

    public static PathResolver Paths(ParseResult result) =>
        new(HostEnvironment.Current, Config(), Overrides(result));

    public static SubcoreConfig Config() => SubcoreConfig.Load(SubcoreConfig.FilePath(HostEnvironment.Current));

    private static Option<string?> Folder(string name, string description)
    {
        return new Option<string?>(name) { Description = description, HelpName = "folder", Recursive = true };
    }
}
