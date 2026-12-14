using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Cli.Commands;

/// <summary>The commands that work on one mod repo. They share their arguments and output.</summary>
internal static class ModCommands
{
    private static readonly Argument<string> Folder = new("mod")
    {
        Description = "The mod's folder, or any folder inside it. The default is the current folder.",
        DefaultValueFactory = _ => ".",
    };

    private static readonly Option<bool> Compact = Flag("--compact", "Print one line, plus the details of anything that fails.");
    private static readonly Option<bool> Json = Flag("--json", "Print the result as one JSON object.");
    private static readonly Option<bool> GameRefs =
        Flag("--game-refs", "Build against the installed game: passes RimWorldDir and HarmonyDir to the mod's projects.");

    private static readonly Option<bool> NoBuild = Flag("--no-build", "Use the DLLs that are already there.");
    private static readonly Option<bool> NoTest = Flag("--no-test", "Skip the tests.");

    public static void AddTo(RootCommand root)
    {
        var codeStyle = Flag("--code-style", "Also fail on code style rules (EnforceCodeStyleInBuild).");
        root.Subcommands.Add(Create(
            "build", "Build the mod in Release. Warnings are errors.", [GameRefs, codeStyle],
            (args, tasks) => [tasks.Build(args.GetValue(codeStyle))]));

        root.Subcommands.Add(Create(
            "test", "Build the mod and run its tests.", [GameRefs],
            (_, tasks) => [tasks.Test()]));

        var verifyOnly = Flag("--check", "Only report what is not formatted, and change nothing.");
        root.Subcommands.Add(Create(
            "format", "Format the mod's C# code.", [verifyOnly],
            (args, tasks) => [tasks.Format(args.GetValue(verifyOnly))]));

        var requireShaders = Flag("--require-shaders", "Fail when shaders cannot be checked because glslangValidator is not installed.");
        root.Subcommands.Add(Create(
            "check", "Check formatting, shaders, the build, the tests and the DLLs that ship.", [GameRefs, requireShaders],
            (args, tasks) => tasks.Check(args.GetValue(requireShaders))));

        root.Subcommands.Add(Create(
            "package", "Build and test the mod, and write a release zip to its artifacts folder.", [GameRefs, NoBuild, NoTest],
            (args, tasks) => tasks.Package(build: !args.GetValue(NoBuild), test: !args.GetValue(NoTest))));

        var takeover = Flag("--takeover", "Delete copies of the mod that Subcore did not make, and deploy in their place.");
        root.Subcommands.Add(Create(
            "deploy", "Build and test the mod, and install it in the game's mods folder.", [GameRefs, NoBuild, NoTest, takeover],
            (args, tasks) => tasks.Deploy(
                GlobalOptions.Paths(args).ModsDir().Path,
                build: !args.GetValue(NoBuild),
                test: !args.GetValue(NoTest),
                takeover: args.GetValue(takeover))));
    }

    private static Command Create(
        string name, string description, Option[] options, Func<ParseResult, ModTasks, IEnumerable<StepResult>> steps)
    {
        var command = new Command(name, description) { Folder };
        foreach (var option in options.Append(Compact).Append(Json))
            command.Options.Add(option);

        command.SetAction(args =>
        {
            var mode = args.GetValue(Json) ? OutputMode.Json : args.GetValue(Compact) ? OutputMode.Compact : OutputMode.Full;
            var reporter = new Reporter(name, mode);
            try
            {
                var tasks = Tasks(args, capture: mode != OutputMode.Full);
                return reporter.Run(tasks, steps(args, tasks));
            }
            catch (SubcoreException e)
            {
                return reporter.Error(e.Message);
            }
        });
        return command;
    }

    private static ModTasks Tasks(ParseResult args, bool capture)
    {
        var mod = ModRepo.Find(Path.GetFullPath(args.GetValue(Folder)!));
        var paths = GlobalOptions.Paths(args);
        var references = args.GetValue(GameRefs) ? GameReferences.Find(paths) : null;
        return new ModTasks(mod, new ToolRunner(capture), references, () => GameShaders(paths));
    }

    private static string? GameShaders(PathResolver paths)
    {
        try
        {
            return Path.Combine(paths.GameDir().Path, "Data/Core/Shaders");
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static Option<bool> Flag(string name, string description) => new(name) { Description = description };
}
