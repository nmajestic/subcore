namespace Subcore.Core.Launch;

/// <summary>How the game's display window is configured.</summary>
public enum WindowMode
{
    /// <summary>Runs with <c>-NoWindow</c> (no OS window; fastest default).</summary>
    Hidden,

    /// <summary>Shows a normal visible window on the user's compositor/display.</summary>
    Visible,

    /// <summary>Runs inside an isolated virtual X11 display via <c>xvfb-run</c> for headless visual captures on Linux.</summary>
    Virtual,
}

/// <summary>Resolved executable, arguments, and environment variables for launching RimWorld.</summary>
public sealed record LaunchCommandSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    bool UsesVirtualDisplay);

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

    /// <summary>Explicit window display mode. When null, derived from <see cref="ShowWindow"/>.</summary>
    public WindowMode? Window { get; init; }

    /// <summary>
    /// When true on Linux with a hidden window, automatically wraps the launch in <c>xvfb-run</c>
    /// if <c>xvfb-run</c> and <c>Xvfb</c> are available on <c>PATH</c>.
    /// </summary>
    public bool HeadlessCapture { get; init; }

    /// <summary>Virtual framebuffer geometry passed to <c>xvfb-run</c> (WIDTHxHEIGHTxDEPTH).</summary>
    public string VirtualScreenSpec { get; init; } = "1280x720x24";

    /// <summary>How long loading may take before the game counts as hung.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Resolves the effective <see cref="WindowMode"/>, preserving backwards compatibility with <see cref="ShowWindow"/>.</summary>
    public WindowMode EffectiveWindowMode => Window ?? (ShowWindow ? WindowMode.Visible : WindowMode.Hidden);
}

/// <summary>A test game that finished loading.</summary>
/// <param name="Pid">The process id, which is also the process group.</param>
/// <param name="LoadSeconds">From the start of the game's log to the line that says it is ready.</param>
/// <param name="ActiveMods">What the game itself reports, in load order.</param>
public sealed record LaunchedGame(
    TestProfile Profile,
    int Pid,
    double LoadSeconds,
    IReadOnlyList<string> ActiveMods,
    string? SocketPath = null,
    bool UsesVirtualDisplay = false);

/// <summary>The game did not start, did not finish loading, or crashed later. It is no longer running.</summary>
/// <param name="problem">What went wrong. The message adds where to find the log and the crash report.</param>
/// <param name="log">Null when the game did not start.</param>
/// <param name="crashReport">The zip the game wrote when it crashed, if it did.</param>
public sealed class LaunchException(string problem, string? log = null, string? crashReport = null)
    : SubcoreException($"{problem}{(log is null ? "" : $"\nLog: {log}")}{(crashReport is null ? "" : $"\nCrash report: {crashReport}")}")
{
    /// <summary>Comes before the log entry that a problem quotes.</summary>
    internal const string LogSays = " The log says:\n";

    /// <summary>The message without the lines of its log entry that this text already shows.</summary>
    public string WithoutEntryIn(string shown)
    {
        var start = problem.IndexOf(LogSays, StringComparison.Ordinal);
        if (start < 0 || string.IsNullOrEmpty(shown))
            return Message;
        // What follows the entry stays, for example that the game could not be closed.
        var lines = problem[(start + LogSays.Length)..].Split('\n');
        var rest = lines.SkipWhile(line => shown.Contains(line.Trim(), StringComparison.Ordinal)).ToList();
        return rest.Count == lines.Length
            ? Message
            : string.Join('\n', [problem[..start], .. rest]) + Message[problem.Length..];
    }

    public string? Log => log;

    public string? CrashReport => crashReport;
}
