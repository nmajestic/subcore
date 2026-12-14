using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Game;

namespace Subcore.Cli.Commands;

internal static class ConfigCommand
{
    public static Command Create()
    {
        var command = new Command("config", "Show the folders Subcore uses and where each one comes from.");
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult result)
    {
        var paths = GlobalOptions.Paths(result);
        var file = SubcoreConfig.FilePath(HostEnvironment.Current);
        Show("config", File.Exists(file) ? file : $"{file} (not created, using defaults)");

        // Show every folder even when one fails, so one run lists everything there is to fix.
        var problems = new List<string>();
        if (Resolve("game", paths.GameDir) is { } game)
        {
            var install = GameInstall.Read(game.Path);
            Show("version", install.SteamBuild is null ? install.Version : $"{install.Version} (Steam build {install.SteamBuild})");
            foreach (var warning in install.Warnings)
                Console.Error.WriteLine($"warning: {warning}");
        }

        Resolve("mods", paths.ModsDir);
        Resolve("projects", paths.ProjectsDir);
        foreach (var problem in problems.Distinct())
            Console.Error.WriteLine($"error: {problem}");
        return problems.Count == 0 ? 0 : 1;

        ResolvedPath? Resolve(string name, Func<ResolvedPath> resolve)
        {
            try
            {
                var path = resolve();
                Show(name, $"{path.Path} ({path.Source})");
                return path;
            }
            catch (SubcoreException e)
            {
                Show(name, "not found");
                problems.Add(e.Message);
                return null;
            }
        }
    }

    private static void Show(string name, string value) => Console.WriteLine($"{name,-9}{value}");
}
