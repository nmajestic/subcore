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

/// <summary>One entry of the game log, with home paths and other private details already removed.</summary>
/// <param name="Line">The line the entry starts on, from 1. 0 when it does not come from a text file.</param>
/// <param name="Category">The logger, such as <c>Verse</c>. It never names the mod.</param>
/// <param name="Message">The text without the stack. Inner exceptions are lines that start with <c> ---> </c>.</param>
/// <param name="Frames">The exception stack from the innermost exception out, then Harmony's patch lines and the log call's stack.</param>
/// <param name="Mods">Package ids of the mods it may come from, most likely first. Empty when nothing points at one.</param>
public sealed record LogEntry(
    DateTimeOffset Time,
    int Line,
    LogSeverity Severity,
    string? Category,
    string Message,
    IReadOnlyList<LogFrame> Frames,
    IReadOnlyList<string> Mods)
{
    /// <summary>The name of the file the entry comes from.</summary>
    public string Source { get; init; } = "";

    /// <summary>
    /// The message with the private details still in it. Only for recognising Subcore's own markers,
    /// because a package id can contain the machine's name. Never show it.
    /// </summary>
    internal string RawMessage { get; init; } = "";

    /// <summary>The run went wrong here, so what follows is missing or only a consequence.</summary>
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

/// <param name="Text">
/// The frame without the leading <c>at</c>, or a patch line of the Harmony mod such as
/// <c>PREFIX some.mod: Verse.Pawn.Tick &lt;- Void SomeMod.Patch:Prefix()</c>.
/// </param>
/// <param name="Kind">Patch lines are <see cref="LogFrameKind.Harmony"/>.</param>
/// <param name="Mod">
/// The package id of the mod the frame belongs to. For a game method that a mod patched, the mod
/// that patched it. Null when unknown.
/// </param>
public sealed record LogFrame(string Text, LogFrameKind Kind, string? Mod);

/// <summary>A mod that log entries can come from.</summary>
/// <param name="Name">The display name, which the game puts in front of failed patches.</param>
/// <param name="Root">The folder the game loads the mod from.</param>
public sealed record LogMod(string PackageId, string Name, string Root);
