using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Cli.Commands;

/// <summary>The commands that work on one mod repo. They share their arguments and output.</summary>
internal static class ModCommands
{
    public static readonly Argument<string> Folder = new("mod")
    {
        Description = "The mod's folder, or any folder inside it. The default is the current folder.",
        DefaultValueFactory = _ => ".",
    };

    public static readonly Option<bool> Compact = Flag("--compact", "Print one line, plus the details of anything that fails.");
    public static readonly Option<bool> Json = Flag("--json", "Print the result as one JSON object.");
    public static readonly Option<bool> GameRefs =
        Flag("--game-refs", "Build against the installed game: passes RimWorldDir and HarmonyDir to the mod's projects.");

    public static readonly Option<bool> NoBuild = Flag("--no-build", "Use the DLLs that are already there.");
    public static readonly Option<bool> NoTest = Flag("--no-test", "Skip the tests.");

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

        root.Subcommands.Add(DeployCommand.Create());
    }

    public static Option<bool> Flag(string name, string description) => new(name) { Description = description };

    public static OutputMode Mode(ParseResult args) =>
        args.GetValue(Json) ? OutputMode.Json : args.GetValue(Compact) ? OutputMode.Compact : OutputMode.Full;

    /// <summary>The mod given on the command line.</summary>
    public static ModRepo FindMod(ParseResult args) => ModRepo.Find(Path.GetFullPath(args.GetValue(Folder)!));

    /// <param name="capture">Whether to keep the tools' output back. The default follows the output mode.</param>
    public static ModTasks Tasks(ParseResult args, ModRepo mod, bool? capture = null)
    {
        var paths = GlobalOptions.Paths(args);
        var references = args.GetValue(GameRefs) ? GameReferences.Find(paths) : null;
        return new ModTasks(mod, new ToolRunner(capture ?? Mode(args) != OutputMode.Full), references, () => GameShaders(paths));
    }

    private static Command Create(
        string name, string description, Option[] options, Func<ParseResult, ModTasks, IEnumerable<StepResult>> steps)
    {
        var command = new Command(name, description) { Folder };
        foreach (var option in options.Append(Compact).Append(Json))
            command.Options.Add(option);

        command.SetAction(args => new Reporter(name, Mode(args)).Run(() => Tasks(args, FindMod(args)), tasks => steps(args, tasks)));
        return command;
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
}
