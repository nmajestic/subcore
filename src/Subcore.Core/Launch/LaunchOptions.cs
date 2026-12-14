namespace Subcore.Core.Launch;

/// <summary>How to launch a test game. The defaults load a test map without showing a window.</summary>
public sealed record LaunchOptions
{
    /// <summary>The test setup: the <see cref="TestProfile"/> to run in, and the extra mods the config file lists for it.</summary>
    public string Profile { get; init; } = TestProfile.DefaultName;

    /// <summary>False stops at the main menu.</summary>
    public bool Map { get; init; } = true;

    /// <summary>Whether a mod that does not list 1.7 as supported is an error instead of a warning.</summary>
    public bool Strict { get; init; }

    /// <summary>Whether to close a test game that is already running. Without this it stops the launch.</summary>
    public bool Restart { get; init; }

    public bool ShowWindow { get; init; }

    /// <summary>How long loading may take before the game counts as hung.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(3);
}

/// <summary>A test game that finished loading.</summary>
/// <param name="Pid">The process id, which is also the process group.</param>
/// <param name="LoadSeconds">From the start of the game's log to the line that says it is ready.</param>
/// <param name="ActiveMods">What the game itself reports, in load order.</param>
public sealed record LaunchedGame(TestProfile Profile, int Pid, double LoadSeconds, IReadOnlyList<string> ActiveMods);

/// <summary>The game did not start, did not finish loading, or crashed later. It is no longer running.</summary>
/// <param name="problem">What went wrong. The message adds where to find the log and the crash report.</param>
/// <param name="log">Null when the game did not start.</param>
/// <param name="crashReport">The zip the game wrote when it crashed, if it did.</param>
public sealed class LaunchException(string problem, string? log = null, string? crashReport = null)
    : SubcoreException($"{problem}{(log is null ? "" : $"\nLog: {log}")}{(crashReport is null ? "" : $"\nCrash report: {crashReport}")}")
{
    public string? Log => log;

    public string? CrashReport => crashReport;
}
