using System.CommandLine;
using System.Runtime.InteropServices;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Cli.Commands;

/// <summary><c>subcore launch</c>, which starts a test game and waits until it has loaded.</summary>
internal static class LaunchCommand
{
    private static readonly LaunchOptions Defaults = new();

    private static readonly Option<bool> NoMap = ModCommands.Flag("--no-map", "Stop at the main menu instead of loading a test map.");
    private static readonly Option<bool> Strict = ModCommands.Flag("--strict", "Fail when a mod does not list RimWorld 1.7 as supported.");
    private static readonly Option<bool> Restart = ModCommands.Flag("--restart", "Close the test game that is running first.");

    private static readonly Option<bool> Wait =
        ModCommands.Flag("--wait", "Keep running until the game closes. Ctrl+C closes the game.");

    private static readonly Option<string> Profile = new("--profile")
    {
        Description = "The test setup to use, from \"profiles\" in the config file.",
        HelpName = "name",
        DefaultValueFactory = _ => Defaults.Profile,
    };

    private static readonly Option<string> Window = new("--window")
    {
        Description = "Whether the game gets a window.",
        DefaultValueFactory = _ => "hidden",
    };

    private static readonly Option<int> Timeout = new("--timeout")
    {
        Description = "How long the game may take to load.",
        HelpName = "seconds",
        DefaultValueFactory = _ => (int)Defaults.Timeout.TotalSeconds,
    };

    static LaunchCommand()
    {
        Window.AcceptOnlyFromAmong("hidden", "visible");
        Timeout.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var seconds) && seconds <= 0)
                result.AddError("--timeout must be more than 0 seconds.");
        });
    }

    public static Command Create()
    {
        var command = new Command("launch", "Start a test game with the deployed mod, and wait until it has loaded.")
        {
            ModCommands.Folder, NoMap, Profile, Strict, Restart, Window, Timeout, Wait,
        };
        command.SetAction(Launch);
        return command;
    }

    private static int Launch(ParseResult args)
    {
        var mod = ModCommands.FindMod(args);
        var options = new LaunchOptions
        {
            Profile = args.GetValue(Profile)!,
            Map = !args.GetValue(NoMap),
            Strict = args.GetValue(Strict),
            Restart = args.GetValue(Restart),
            ShowWindow = args.GetValue(Window) == "visible",
            Timeout = TimeSpan.FromSeconds(args.GetValue(Timeout)),
        };

        var json = GlobalOptions.WantsJson(args);
        var warnings = new List<string>();
        var launcher = new GameLauncher(HostEnvironment.Current, GlobalOptions.Config(), GlobalOptions.Paths(args), warning =>
        {
            warnings.Add(warning);
            if (!json)
                Console.Error.WriteLine($"warning: {warning}");
        });

        // Nobody can see or hear a test game, so it must not stay behind when the launch is interrupted.
        using var stop = new CancellationTokenSource();
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);

        LaunchedGame? game = null;
        try
        {
            game = launcher.Launch(mod, options, stop.Token);
            if (!json)
                Console.WriteLine(
                    $"PASS launch {mod.FolderName}: {(options.Map ? "map" : "menu")} ready in {game.LoadSeconds:0.0}s (pid {game.Pid}, profile {options.Profile})");
            if (args.GetValue(Wait))
                launcher.WaitForExit(game, stop.Token);
            return Reporter.For(args).Finish(text: null, Details());
        }
        catch (Exception e) when (Reporter.IsExpected(e))
        {
            var failure = e as LaunchException;
            return Reporter.For(args).Finish(
                text: null, Details(failure), failure is null ? ExitCodes.Failure : ExitCodes.LaunchFailed, e.Message);
        }

        void Stop(PosixSignalContext signal)
        {
            signal.Cancel = true;
            stop.Cancel();
        }

        object Details(LaunchException? failure = null) => new
        {
            Mod = new { mod.PackageId, mod.Version, Path = mod.Root },
            options.Profile,
            game?.Pid,
            game?.LoadSeconds,
            Log = failure?.Log ?? game?.Profile.PlayerLog,
            failure?.CrashReport,
            game?.ActiveMods,
            Warnings = warnings,
        };
    }
}
