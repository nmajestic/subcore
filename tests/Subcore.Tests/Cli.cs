using System.Diagnostics;

namespace Subcore.Tests;

/// <summary>Runs the real command line.</summary>
internal static class Cli
{
    /// <param name="home">Takes the config file and the test profiles, which keeps the user's own out of the tests.</param>
    public static Process Start(string home, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "subcore.dll"), .. args])
        {
            RedirectStandardOutput = true,
        };
        start.Environment["XDG_CONFIG_HOME"] = home;
        start.Environment["XDG_CACHE_HOME"] = home;
        start.Environment["XDG_RUNTIME_DIR"] = home;
        start.Environment["APPDATA"] = home;
        start.Environment["LOCALAPPDATA"] = home;
        return Process.Start(start)!;
    }

    public static (int ExitCode, string Output) Run(string home, params string[] args)
    {
        using var process = Start(home, args);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
