using System.CommandLine;
using System.Diagnostics;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Cli.Commands;

/// <summary><c>subcore deploy</c>, for one mod or for every mod in the projects folder.</summary>
internal static class DeployCommand
{
    private const string Name = "deploy";

    private static readonly Option<bool> All =
        ModCommands.Flag("--all", "Deploy every mod in the projects folder. One that fails does not stop the rest.");

    private static readonly Option<bool> Takeover =
        ModCommands.Flag("--takeover", "Delete copies of the mod that Subcore did not make, and deploy in their place.");

    public static Command Create()
    {
        var command = new Command(Name, "Build and test the mod, and install it in the game's mods folder.")
        {
            ModCommands.Folder, All, Takeover,
            ModCommands.GameRefs, ModCommands.NoBuild, ModCommands.NoTest, ModCommands.Compact, ModCommands.Json,
        };
        command.Validators.Add(result =>
        {
            if (result.GetValue(All) && result.GetResult(ModCommands.Folder) is { Implicit: false })
                result.AddError("Pass a mod or --all, not both.");
        });
        command.SetAction(args =>
        {
            if (args.GetValue(All))
                return DeployAll(args);
            return new Reporter(Name, ModCommands.Mode(args)).Run(
                () => ModCommands.Tasks(args),
                tasks => Steps(args, tasks, GlobalOptions.Paths(args).ModsDir().Path));
        });
        return command;
    }

    private static int DeployAll(ParseResult args)
    {
        var mode = ModCommands.Mode(args);
        var total = Stopwatch.StartNew();
        string modsDir;
        ProjectMods projects;
        try
        {
            var paths = GlobalOptions.Paths(args);
            modsDir = paths.ModsDir().Path;
            var projectsDir = paths.ProjectsDir().Path;
            projects = ProjectMods.Find(projectsDir, GlobalOptions.Config().IgnoreProjects);
            if (projects.Mods.Count == 0)
                throw new SubcoreException($"There are no mods to deploy in {projectsDir}. A mod is a folder with About/About.xml.");
        }
        catch (Exception e) when (Reporter.IsExpected(e))
        {
            return new Reporter(Name, mode).Error(e.Message);
        }

        List<string> deployed = [], failed = [];
        List<object> results = [];
        foreach (var project in projects.Mods)
        {
            var name = Path.GetFileName(project.Folder);
            if (mode == OutputMode.Full)
                Console.WriteLine($"=== {name}");

            var reporter = new Reporter(Name, mode, results.Add);
            var exit = project.Mod is { } mod
                ? reporter.Run(() => ModCommands.Tasks(args, mod), tasks => Steps(args, tasks, modsDir))
                : reporter.Error(project.Problem!);
            (exit == 0 ? deployed : failed).Add(name);
            if (mode == OutputMode.Full)
                Console.WriteLine();
        }

        var ok = failed.Count == 0;
        if (mode == OutputMode.Json)
        {
            Reporter.WriteJson(new { Command = Name, Ok = ok, Mods = results, projects.Ignored });
        }
        else
        {
            var lists = new[] { ("deployed", deployed), ("failed", failed), ("ignored", projects.Ignored) }
                .Where(list => list.Item2.Count > 0)
                .Select(list => $"{list.Item1} {string.Join(", ", list.Item2)}");
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {Name} --all: {string.Join("; ", lists)} ({total.Elapsed.TotalSeconds:0.0}s)");
        }

        return ok ? 0 : 1;
    }

    private static IEnumerable<StepResult> Steps(ParseResult args, ModTasks tasks, string modsDir) =>
        tasks.Deploy(
            modsDir,
            build: !args.GetValue(ModCommands.NoBuild),
            test: !args.GetValue(ModCommands.NoTest),
            takeover: args.GetValue(Takeover));
}
