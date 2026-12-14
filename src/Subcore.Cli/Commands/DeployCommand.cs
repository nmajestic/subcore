using System.CommandLine;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Cli.Commands;

/// <summary><c>subcore deploy</c>, for one mod or for every mod in the projects folder.</summary>
internal static class DeployCommand
{
    private static readonly Option<bool> All =
        ModCommands.Flag("--all", "Deploy every mod in the projects folder. One that fails does not stop the rest.");

    private static readonly Option<bool> Watch =
        ModCommands.Flag("--watch", "Keep running, and deploy again when the mod's files change. Prints like --compact.");

    private static readonly Option<bool> Takeover =
        ModCommands.Flag("--takeover", "Delete copies of the mod that Subcore did not make, and deploy in their place.");

    public static Command Create()
    {
        var command = new Command("deploy", "Build and test the mod, and install it in the game's mods folder.")
        {
            ModCommands.Folder, All, Watch, Takeover,
            ModCommands.GameRefs, ModCommands.NoBuild, ModCommands.NoTest, ModCommands.Compact,
        };
        command.Validators.Add(result =>
        {
            if (result.GetValue(All) && result.GetResult(ModCommands.Folder) is { Implicit: false })
                result.AddError("Pass a mod or --all, not both.");
            if (result.GetValue(All) && result.GetValue(Watch))
                result.AddError("--watch works on one mod, so it cannot be combined with --all.");
        });
        command.SetAction(args =>
        {
            if (args.GetValue(All))
                return DeployAll(args);
            if (args.GetValue(Watch))
                return DeployOnChanges(args);
            return Reporter.For(args).Run(
                () => ModCommands.Tasks(args, ModCommands.FindMod(args)),
                tasks => Steps(args, tasks, GlobalOptions.Paths(args).ModsDir().Path));
        });
        return command;
    }

    private static int DeployAll(ParseResult args)
    {
        var mode = ModCommands.Mode(args);
        var total = Stopwatch.StartNew();
        var paths = GlobalOptions.Paths(args);
        var modsDir = paths.ModsDir().Path;
        var projectsDir = paths.ProjectsDir().Path;
        var projects = ProjectMods.Find(projectsDir, GlobalOptions.Config().IgnoreProjects);
        if (projects.Mods.Count == 0)
            throw new SubcoreException($"There are no mods to deploy in {projectsDir}. A mod is a folder with About/About.xml.");

        List<string> deployed = [], failed = [];
        List<JsonObject> results = [];
        var exitCode = ExitCodes.Success;
        foreach (var project in projects.Mods)
        {
            var name = Path.GetFileName(project.Folder);
            if (mode == OutputMode.Full)
                Console.WriteLine($"=== {name}");

            var result = Reporter.For(args, results.Add).Run(
                () => ModCommands.Tasks(args, project.Mod ?? throw new SubcoreException(project.Problem!)),
                tasks => Steps(args, tasks, modsDir));
            (result == ExitCodes.Success ? deployed : failed).Add(name);

            // One mod that does not build decides the exit code, whatever else failed.
            if (exitCode != ExitCodes.BuildFailed && result != ExitCodes.Success)
                exitCode = result;
            if (mode == OutputMode.Full)
                Console.WriteLine();
        }

        var lists = new[] { ("deployed", deployed), ("failed", failed), ("ignored", projects.Ignored) }
            .Where(list => list.Item2.Count > 0)
            .Select(list => $"{list.Item1} {string.Join(", ", list.Item2)}");
        return Reporter.For(args).Finish(
            $"{(failed.Count == 0 ? "PASS" : "FAIL")} deploy --all: {string.Join("; ", lists)} ({total.Elapsed.TotalSeconds:0.0}s)",
            new { Mods = results, projects.Ignored },
            exitCode);
    }

    private static int DeployOnChanges(ParseResult args)
    {
        var mode = GlobalOptions.WantsJson(args) ? OutputMode.Json : OutputMode.Compact;
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // The terminal also sends Ctrl+C to a running build, which ends it. An install in progress
            // gets to finish, unless Ctrl+C is pressed again.
            e.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        };

        var root = ModCommands.FindMod(args).Root;
        if (mode == OutputMode.Compact)
            Console.WriteLine($"Watching {root}. Press Ctrl+C to stop.");

        // The mod is opened again each time, because its config and load folders can change too.
        new ModWatcher(root, batch => new Reporter(args.CommandResult.Command.Name, mode).Run(
            () => ModCommands.Tasks(args, ModRepo.Open(root), capture: true),
            tasks => Steps(args, tasks, GlobalOptions.Paths(args).ModsDir().Path, batch.Rebuild)) == ExitCodes.Success).Run(stop.Token);

        // A failed deploy does not end the watch, so it does not decide the exit code either.
        return ExitCodes.Success;
    }

    /// <param name="rebuild">False when no C# code changed, so the build and the tests have nothing new to do.</param>
    private static IEnumerable<StepResult> Steps(ParseResult args, ModTasks tasks, string modsDir, bool rebuild = true) =>
        tasks.Deploy(
            modsDir,
            build: rebuild && !args.GetValue(ModCommands.NoBuild),
            test: rebuild && !args.GetValue(ModCommands.NoTest),
            takeover: args.GetValue(Takeover));
}
