namespace Subcore.Core.Launch;

public enum WindowMode
{
    Hidden,
    Visible,
    Virtual,
}

public sealed record LaunchCommandSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    bool UsesVirtualDisplay);

public sealed record LaunchOptions
{
    public string Profile { get; init; } = TestProfile.DefaultName;

    public bool Map { get; init; } = true;

    public bool Strict { get; init; }

    public bool Restart { get; init; }

    public bool ShowWindow { get; init; }

    public WindowMode? Window { get; init; }

    public bool HeadlessCapture { get; init; }

    public string VirtualScreenSpec { get; init; } = "1280x720x24";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(3);

    public WindowMode EffectiveWindowMode => Window ?? (ShowWindow ? WindowMode.Visible : WindowMode.Hidden);
}

public sealed record LaunchedGame(
    TestProfile Profile,
    int Pid,
    double LoadSeconds,
    IReadOnlyList<string> ActiveMods,
    string? SocketPath = null,
    bool UsesVirtualDisplay = false);

public sealed class LaunchException(string problem, string? log = null, string? crashReport = null)
    : SubcoreException($"{problem}{(log is null ? "" : $"\nLog: {log}")}{(crashReport is null ? "" : $"\nCrash report: {crashReport}")}")
{
    internal const string LogSays = " The log says:\n";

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
