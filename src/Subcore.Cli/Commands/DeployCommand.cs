using System.CommandLine;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Logs;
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

    private static readonly Option<bool> Launch = ModCommands.Flag(
        "--launch",
        $"Then restart the test game with the mod, and show the errors in its log. Goes with {string.Join(", ", LaunchCommand.Shared.Select(option => option.Name))}.");

    public static Command Create()
    {
        var command = new Command("deploy", "Build and test the mod, and install it in the game's mods folder.")
        {
            ModCommands.Folder, All, Watch, Takeover,
            ModCommands.GameRefs, ModCommands.NoBuild, ModCommands.NoTest, ModCommands.Compact, Launch,
        };
        foreach (var option in LaunchCommand.Shared)
            command.Options.Add(option);
        command.Validators.Add(result =>
        {
            if (result.GetValue(All) && result.GetResult(ModCommands.Folder) is { Implicit: false })
                result.AddError("Pass a mod or --all, not both.");
            if (result.GetValue(All) && result.GetValue(Watch))
                result.AddError("--watch works on one mod, so it cannot be combined with --all.");
            if (result.GetValue(All) && result.GetValue(Launch))
                result.AddError("--launch works on one mod, so it cannot be combined with --all.");
            if (!result.GetValue(Launch))
            {
                foreach (var option in LaunchCommand.Shared.Where(option => result.GetResult(option) is { Implicit: false }))
                    result.AddError($"{option.Name} only works together with --launch.");
            }
        });
        command.SetAction(args =>
        {
            if (args.GetValue(All))
                return DeployAll(args);
            if (args.GetValue(Launch))
                LaunchCommand.CheckSetup(args);
            if (args.GetValue(Watch))
                return DeployOnChanges(args);
            return DeployOne(args, Reporter.For(args), () => ModCommands.Tasks(args, ModCommands.FindMod(args)), rebuild: true, (reporter, mod) =>
            {
                using var signals = new StopSignals();
                return LaunchAndReadLog(args, reporter, mod, signals.Token);
            });
        });
        return command;
    }

    /// <summary>Deploys one mod, and goes on with <paramref name="launch"/> when that worked and <c>--launch</c> was given.</summary>
    private static int DeployOne(
        ParseResult args, Reporter reporter, Func<ModTasks> prepare, bool rebuild, Func<Reporter, ModRepo, NextResult> launch)
    {
        var launches = args.GetValue(Launch);
        if (launches)
        {
            // So the JSON object has them too when it does not get that far.
            reporter.SetPart("launch", null);
            reporter.SetPart("log", null);
        }

        return reporter.Run(
            prepare,
            tasks => Steps(args, tasks, GlobalOptions.Paths(args).ModsDir().Path, rebuild),
            launches ? mod => launch(reporter, mod) : null);
    }

    /// <summary>Closes the running test game, starts a new one, and shows what its log says once it has loaded.</summary>
    /// <param name="started">Gets the game when it is ready, before its log is read, because reading that can fail.</param>
    private static NextResult LaunchAndReadLog(
        ParseResult args, Reporter reporter, ModRepo mod, CancellationToken stop, Action<LaunchedGame>? started = null)
    {
        var launch = LaunchCommand.Launch(args, mod, restart: true, stop);
        if (launch.Game is { } game)
            started?.Invoke(game);
        reporter.SetPart("launch", launch.Details);

        LogSummary? summary = null;
        try
        {
            // Without a path the game did not start, and the log is the one of an earlier run.
            if (launch.Failure is null)
                summary = RunLog.Open(TestProfile.Open(HostEnvironment.Current, launch.Profile)).ReadAfter(LaunchCommand.TimeBeforeLog(args), stop);
            else if (launch.Failure is LaunchException { Log: not null })
                summary = RunLog.Open(TestProfile.Open(HostEnvironment.Current, launch.Profile)).Read();
        }
        catch (Exception e) when (launch.Failure is not null && Reporter.IsExpected(e))
        {
            // The game ended before it wrote a log. The launch's own problem says more.
        }

        reporter.SetPart("log", summary is null ? null : LogCommand.Details(summary));
        if (launch.Failure is not null)
        {
            var text = summary?.ToText() ?? "";
            var error = launch.Failure is LaunchException failure ? failure.WithoutEntryIn(text) : launch.Failure.Message;
            return new NextResult($"FAIL launch {mod.FolderName}\n{text}".TrimEnd(), launch.ExitCode, error);
        }

        if (stop.IsCancellationRequested)
        {
            GameStopper.Stop(launch.Game!.Profile, launch.Game.Pid);
            return new NextResult(
                $"FAIL launch {mod.FolderName}", ExitCodes.LaunchFailed, "Interrupted before the log was complete, so the game was closed.");
        }

        return new NextResult(summary!.ToText(), LogCommand.ExitCode(summary));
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
        var launches = args.GetValue(Launch);
        using var signals = launches ? new StopSignals() : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(signals?.Token ?? CancellationToken.None);
        if (!launches)
        {
            Console.CancelKeyPress += (_, e) =>
            {
                // The terminal also sends Ctrl+C to a running build, which ends it. An install in progress
                // gets to finish, unless Ctrl+C is pressed again.
                e.Cancel = !stop.IsCancellationRequested;
                stop.Cancel();
            };
        }

        var root = ModCommands.FindMod(args).Root;
        if (mode == OutputMode.Compact)
            Console.WriteLine($"Watching {root}. Press Ctrl+C to stop{(launches ? " and close the test game" : "")}.");

        LaunchedGame? game = null;
        try
        {
            new ModWatcher(root, Redeploy, builds: !args.GetValue(ModCommands.NoBuild)).Run(stop.Token);
        }
        finally
        {
            // Not a game that someone else started since then.
            if (game is not null)
                GameStopper.Stop(game.Profile, game.Pid);
        }

        // A failed deploy does not end the watch, so it does not decide the exit code either.
        return ExitCodes.Success;

        bool Redeploy(WatchBatch batch)
        {
            var deployed = false;
            // The mod is opened again each time, because its config and load folders can change too.
            var exitCode = DeployOne(
                args, new Reporter(args.CommandResult.Command.Name, mode),
                () => ModCommands.Tasks(args, ModRepo.Open(root), capture: true), batch.Rebuild, (reporter, mod) =>
                {
                    deployed = true;
                    // A launch that fails early leaves the game from before running.
                    return LaunchAndReadLog(args, reporter, mod, stop.Token, started => game = started);
                });
            return deployed || exitCode == ExitCodes.Success;
        }
    }

    /// <param name="rebuild">False when no C# code changed, so the build and the tests have nothing new to do.</param>
    private static IEnumerable<StepResult> Steps(ParseResult args, ModTasks tasks, string modsDir, bool rebuild = true) =>
        tasks.Deploy(
            modsDir,
            build: rebuild && !args.GetValue(ModCommands.NoBuild),
            test: rebuild && !args.GetValue(ModCommands.NoTest),
            takeover: args.GetValue(Takeover));
}
