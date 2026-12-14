using System.CommandLine;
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

    private static int Run(ParseResult args)
    {
        var paths = GlobalOptions.Paths(args);
        var file = SubcoreConfig.FilePath(HostEnvironment.Current);
        var exists = File.Exists(file);

        // Show every folder even when one fails, so one run lists everything there is to fix.
        var problems = new List<string>();
        var game = Try(paths.GameDir);
        var install = game is null ? null : Try(() => GameInstall.Read(game.Path));
        var mods = Try(paths.ModsDir);
        var projects = Try(paths.ProjectsDir);

        List<string> lines = [Line("config", exists ? file : $"{file} (not created, using defaults)"), Line("game", Describe(game))];
        if (install is not null)
        {
            lines.Add(Line("version", install.SteamBuild is null ? install.Version : $"{install.Version} (Steam build {install.SteamBuild})"));
            lines.AddRange(install.Warnings.Select(warning => $"warning: {warning}"));
        }

        lines.Add(Line("mods", Describe(mods)));
        lines.Add(Line("projects", Describe(projects)));

        return Reporter.For(args).Finish(
            string.Join('\n', lines),
            new
            {
                Config = new { Path = file, Exists = exists },
                Game = game,
                install?.Version,
                install?.SteamBuild,
                Mods = mods,
                Projects = projects,
                Warnings = install?.Warnings ?? [],
            },
            problems.Count == 0 ? ExitCodes.Success : ExitCodes.Failure,
            problems.Count == 0 ? null : string.Join('\n', problems.Distinct()));

        T? Try<T>(Func<T> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                problems.Add(e.Message);
                return null;
            }
        }
    }

    private static string Describe(ResolvedPath? path) => path is null ? "not found" : $"{path.Path} ({path.Source})";

    private static string Line(string name, string value) => $"{name,-9}{value}";
}
