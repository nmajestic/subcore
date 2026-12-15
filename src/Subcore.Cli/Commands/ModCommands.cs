using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Lint;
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
            (_, tasks) => tasks.BuildAndTest()));

        var verifyOnly = Flag("--check", "Only report what is not formatted, and change nothing.");
        root.Subcommands.Add(Create(
            "format", "Format the mod's C# code.", [verifyOnly],
            (args, tasks) => [tasks.Format(args.GetValue(verifyOnly))]));

        var requireShaders = Flag("--require-shaders", "Fail when shaders cannot be checked because glslangValidator is not installed.");
        var preflight = Flag("--preflight", "Run compound XML def, patch, Harmony, and static lint verification in one call.");
        var conflicts = Flag("--conflicts", "Include Harmony cross-mod conflict analysis during --preflight.");
        var strict = Flag("--strict", "Fail --preflight on warnings as well as errors.");
        var checkCommand = new Command("check", "Check formatting, shaders, the build, the tests and the DLLs that ship.")
        {
            Folder, GameRefs, requireShaders, preflight, conflicts, strict, Compact,
        };
        checkCommand.SetAction(args => args.GetValue(preflight)
            ? RunPreflight(args, args.GetValue(conflicts), args.GetValue(strict))
            : Reporter.For(args).Run(() => Tasks(args, FindMod(args)), tasks => tasks.Check(args.GetValue(requireShaders))));
        root.Subcommands.Add(checkCommand);

        root.Subcommands.Add(Create(
            "package", "Build and test the mod, and write a release zip to its artifacts folder.", [GameRefs, NoBuild, NoTest],
            (args, tasks) => tasks.Package(build: !args.GetValue(NoBuild), test: !args.GetValue(NoTest))));

        root.Subcommands.Add(DeployCommand.Create());
        root.Subcommands.Add(LaunchCommand.Create());
    }

    public static Option<bool> Flag(string name, string description) => new(name) { Description = description };

    public static OutputMode Mode(ParseResult args) =>
        GlobalOptions.WantsJson(args) ? OutputMode.Json : args.GetValue(Compact) ? OutputMode.Compact : OutputMode.Full;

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
        foreach (var option in options.Append(Compact))
            command.Options.Add(option);

        command.SetAction(args => Reporter.For(args).Run(() => Tasks(args, FindMod(args)), tasks => steps(args, tasks)));
        return command;
    }

    private static int RunPreflight(ParseResult args, bool includeConflicts, bool strict)
    {
        var reporter = Reporter.For(args);
        var modRoot = TryFindModRoot(args);
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var overrides = new PathOverrides(
            args.GetValue<string?>("--projects-dir"),
            args.GetValue<string?>("--game-dir"),
            args.GetValue<string?>("--mods-dir"));

        string? gameDir = null;
        try
        {
            gameDir = new PathResolver(host, config, overrides).GameDir().Path;
        }
        catch (SubcoreException)
        {
            gameDir = overrides.GameDir;
        }

        DefDatabaseHandle? defHandle = null;
        SourceIndexHandle? sourceHandle = null;
        string? defSkipReason = null;
        string? indexSkipReason = null;
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            try
            {
                defHandle = new DefDatabaseManager(host, config, overrides)
                    .EnsureReady(includeMods: true, extraModPaths: [modRoot]);
            }
            catch (SubcoreException ex)
            {
                defSkipReason = ex.Message;
            }

            try
            {
                sourceHandle = new IndexManager(host, config, overrides)
                    .EnsureReady(includeMods: true);
            }
            catch (SubcoreException ex)
            {
                indexSkipReason = ex.Message;
            }
        }

        var redirects = !string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir)
            ? AssemblyRedirects.LoadFromGameDir(gameDir)
            : AssemblyRedirects.Empty;

        var report = PreflightService.Run(modRoot, new PreflightOptions(
            GameDir: gameDir,
            SourceIndex: sourceHandle,
            DefDatabase: defHandle,
            IncludeMods: true,
            IncludeConflicts: includeConflicts,
            Strict: strict,
            Redirects: redirects,
            DefSkipReason: defSkipReason,
            IndexSkipReason: indexSkipReason));

        var payload = new
        {
            report.ModRoot,
            report.PackageId,
            report.StatusLine,
            report.ErrorCount,
            report.WarningCount,
            report.TotalIssues,
            report.LeftOut,
            report.Sections,
            report.Issues,
        };

        return reporter.Finish(
            PreflightService.FormatReport(report),
            payload,
            report.Ok ? ExitCodes.Success : ExitCodes.Failure);
    }

    private static string TryFindModRoot(ParseResult args)
    {
        try
        {
            return FindMod(args).Root;
        }
        catch (SubcoreException)
        {
            return Path.GetFullPath(args.GetValue(Folder)!);
        }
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
