using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Mods;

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
        Description = "How the game window is shown: hidden (-NoWindow), visible, or virtual (Xvfb on Linux).",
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
        Window.AcceptOnlyFromAmong("hidden", "visible", "virtual");
        Timeout.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var seconds) && seconds <= 0)
                result.AddError("--timeout must be more than 0 seconds.");
        });
    }

    /// <summary>The options that <c>deploy --launch</c> takes too. It always restarts, and <c>--watch</c> is its way to keep running.</summary>
    public static IReadOnlyList<Option> Shared { get; } = [NoMap, Profile, Strict, Window, Timeout];

    /// <summary>
    /// How long <c>deploy --launch</c> lets the game run before it reads the log. Five seconds on a map are
    /// about 300 ticks. Nothing ticks in the menu, so there it only has to write what it has logged.
    /// </summary>
    public static TimeSpan TimeBeforeLog(ParseResult args) => TimeSpan.FromSeconds(args.GetValue(NoMap) ? 1 : 5);

    public static Command Create()
    {
        var command = new Command("launch", "Start a test game with the deployed mod, and wait until it has loaded.")
        {
            ModCommands.Folder,
        };
        foreach (var option in Shared.Concat([Restart, Wait]))
            command.Options.Add(option);
        command.SetAction(args =>
        {
            using var signals = new StopSignals();
            var result = Launch(args, ModCommands.FindMod(args), args.GetValue(Restart), signals.Token);
            return Reporter.For(args).Finish(text: null, result.Details, result.ExitCode, result.Failure?.Message);
        });
        return command;
    }

    /// <summary>Finds mistakes in the setup that would stop a launch after a deploy, so they do not cost a build first.</summary>
    public static void CheckSetup(ParseResult args)
    {
        var profile = args.GetValue(Profile)!;
        _ = GlobalOptions.Config().Profile(profile);
        _ = TestProfile.Open(HostEnvironment.Current, profile);
        _ = GameLauncher.GameModsDir(GlobalOptions.Paths(args));
    }

    /// <summary>Launches the game as the command line says. Prints that it is ready, and any warnings, unless the output is JSON.</summary>
    public static LaunchResult Launch(ParseResult args, ModRepo mod, bool restart, CancellationToken stop)
    {
        var windowMode = args.GetValue(Window) switch
        {
            "visible" => WindowMode.Visible,
            "virtual" => WindowMode.Virtual,
            _ => WindowMode.Hidden,
        };
        var options = new LaunchOptions
        {
            Profile = args.GetValue(Profile)!,
            Map = !args.GetValue(NoMap),
            Strict = args.GetValue(Strict),
            Restart = restart,
            ShowWindow = windowMode == WindowMode.Visible,
            Window = windowMode,
            Timeout = TimeSpan.FromSeconds(args.GetValue(Timeout)),
        };

        var json = GlobalOptions.WantsJson(args);
        var warnings = new List<string>();
        LaunchedGame? game = null;
        try
        {
            var launcher = new GameLauncher(HostEnvironment.Current, GlobalOptions.Config(), GlobalOptions.Paths(args), warning =>
            {
                warnings.Add(warning);
                if (!json)
                    Console.Error.WriteLine($"warning: {warning}");
            });
            game = launcher.Launch(mod, options, stop);
            if (!json)
                Console.WriteLine(
                    $"PASS launch {mod.FolderName}: {(options.Map ? "map" : "menu")} ready in {game.LoadSeconds:0.0}s (pid {game.Pid}, profile {options.Profile})");
            if (args.GetValue(Wait))
                launcher.WaitForExit(game, stop);
            return new LaunchResult(mod, options.Profile, warnings, game, Failure: null);
        }
        catch (Exception e) when (Reporter.IsExpected(e))
        {
            return new LaunchResult(mod, options.Profile, warnings, game, e);
        }
    }
}

/// <param name="Game">The game that got ready. It may have crashed since then.</param>
/// <param name="Failure">What went wrong, if something did.</param>
internal sealed record LaunchResult(ModRepo Mod, string Profile, IReadOnlyList<string> Warnings, LaunchedGame? Game, Exception? Failure)
{
    public int ExitCode => Failure switch
    {
        null => ExitCodes.Success,
        LaunchException => ExitCodes.LaunchFailed,
        _ => ExitCodes.Failure,
    };

    /// <summary>The launch for JSON output.</summary>
    public object Details
    {
        get
        {
            var failure = Failure as LaunchException;
            return new
            {
                Mod = new { Mod.PackageId, Mod.Version, Path = Mod.Root },
                Profile,
                Game?.Pid,
                Game?.LoadSeconds,
                Log = failure?.Log ?? Game?.Profile.PlayerLog,
                failure?.CrashReport,
                Game?.ActiveMods,
                Warnings,
            };
        }
    }
}
