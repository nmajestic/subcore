using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Cli.Commands;

internal static class StopCommand
{
    public static Command Create()
    {
        var command = new Command("stop", "Close every test game that is running.");
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult args)
    {
        var stopped = new List<(string Profile, StopResult Result)>();
        var problems = new List<string>();
        foreach (var profile in TestProfile.Running(HostEnvironment.Current))
        {
            // One game that cannot be stopped is no reason to leave the others running.
            try
            {
                var result = GameStopper.Stop(profile);
                if (result.Outcome != StopOutcome.NotRunning)
                    stopped.Add((profile.Name, result));
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                problems.Add(e.Message);
            }
        }

        var text = stopped.Count > 0 ? string.Join('\n', stopped.Select(game => $"{game.Profile}: {Describe(game.Result)}"))
            : problems.Count == 0 ? "No test game is running."
            : null;
        return Reporter.For(args).Finish(
            text,
            new
            {
                Games = stopped.Select(game => new
                {
                    game.Profile,
                    Outcome = game.Result.Outcome.ToString().ToLowerInvariant(),
                    game.Result.CrashReport,
                    game.Result.CrashKilled,
                }),
            },
            problems.Count == 0 ? ExitCodes.Success : ExitCodes.Failure,
            problems.Count == 0 ? null : string.Join('\n', problems));
    }

    private static string Describe(StopResult result) => result.Outcome switch
    {
        StopOutcome.Normal => "closed normally",
        StopOutcome.Forced => "forced, because the game did not close when asked",
        _ => "had already crashed"
            + (result.CrashKilled ? ", and had to be killed" : "")
            + (result.CrashReport is null ? ", without a crash report" : $", crash report: {result.CrashReport}"),
    };
}
