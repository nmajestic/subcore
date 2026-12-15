namespace Subcore.Core.Logs;

public enum LogSeverity
{
    Trace,
    Debug,
    Info,
    Warning,
    Error,
    Critical,
}

public sealed record LogEntry(
    DateTimeOffset Time,
    int Line,
    LogSeverity Severity,
    string? Category,
    string Message,
    IReadOnlyList<LogFrame> Frames,
    IReadOnlyList<string> Mods)
{
    public string Source { get; init; } = "";

    /// <summary>
    /// The message with the private details still in it. Only for recognising Subcore's own markers,
    /// because a package id can contain the machine's name. Never show it.
    /// </summary>
    internal string RawMessage { get; init; } = "";

    public bool IsRootCause { get; init; }

    /// <summary>
    /// Written by the engine, not by the game or a mod. Most of it is noise:
    /// <c>NativeAllocationRuntime</c> alone logs about 1,800 warnings in a normal run.
    /// </summary>
    public bool IsEngine => Mods.Count == 0 && !IsRootCause && IsEngineCategory(Category);

    internal static bool IsEngineCategory(string? category) =>
        category is not (null or "Verse" or "UnityDebug" or "UnityWorld" or "Crash" or HarmonyLog.Category);
}

public enum LogFrameKind
{
    Game,
    Harmony,
    Mod,
    Engine,
}

public sealed record LogFrame(string Text, LogFrameKind Kind, string? Mod);

public sealed record LogMod(string PackageId, string Name, string Root);
