using System.Diagnostics;
using System.Globalization;

namespace Subcore.Core.Launch;

public enum StopOutcome
{
    /// <summary>There was no game to stop.</summary>
    NotRunning,

    /// <summary>The game closed when it was asked to.</summary>
    Normal,

    /// <summary>The game did not close in time, so it was killed.</summary>
    Forced,

    /// <summary>The game crashed before or while it was stopped.</summary>
    Crashed,
}

/// <param name="CrashReport">
/// The zip with the crash report, when the game crashed and wrote one. It holds a dump of the game's
/// memory, which can have private data in it: pass on the path, never the contents.
/// </param>
/// <param name="CrashKilled">Whether the game crashed, but had to be killed because it did not end by itself.</param>
public sealed record StopResult(StopOutcome Outcome, string? CrashReport, bool CrashKilled = false);

/// <summary>Closes the game in a <see cref="TestProfile"/>.</summary>
public static class GameStopper
{
    // A game without a window can take 3 s to close, and one that is still loading 8 s.
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(15);

    // A crash report takes about 2 s.
    private static readonly TimeSpan CrashTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Closes the game and waits until the profile is free. A game that has crashed gets no signal,
    /// because that would stop it from writing its crash report. Dispose the <see cref="ProfileLock"/>
    /// first, or the profile never becomes free.
    /// </summary>
    /// <param name="onlyPid">Do nothing when the profile has another game than this one by now.</param>
    /// <param name="exitTimeout">How long the game may take to close before it is killed.</param>
    /// <param name="crashTimeout">How long a crashed game may take to write its report.</param>
    /// <param name="startTimeout">How long to wait for a game that is just being started.</param>
    public static StopResult Stop(
        TestProfile profile, int? onlyPid = null, TimeSpan? exitTimeout = null, TimeSpan? crashTimeout = null, TimeSpan? startTimeout = null)
    {
        if (onlyPid is not null && profile.GamePid != onlyPid)
            return new StopResult(StopOutcome.NotRunning, null);
        if (WaitForGame(profile, startTimeout ?? StartTimeout) is not { } pid || pid != (onlyPid ?? pid))
            return new StopResult(StopOutcome.NotRunning, null);

        var exitLimit = exitTimeout ?? ExitTimeout;

        var crashed = HasCrashed();
        if (!crashed)
        {
            GameProcesses.Find(profile).Signal(GameProcesses.Terminate);
            WaitUntil(() => HasEnded() || (crashed = HasCrashed()), exitLimit);
            crashed = crashed || HasCrashed();
        }

        if (crashed)
        {
            // The crash handler holds the lock too, so once that is free the report is complete.
            if (WaitUntil(() => HasEnded() || FindReport(profile) is not null, crashTimeout ?? CrashTimeout))
                WaitUntil(HasEnded, exitLimit);
        }

        var killed = !HasEnded();
        if (killed)
        {
            GameProcesses.Find(profile).Signal(GameProcesses.Kill);
            if (!WaitUntil(HasEnded, KillTimeout))
            {
                var inspectCmd = OperatingSystem.IsWindows() ? $"tasklist /FI \"PID eq {pid}\"" : $"ps -s {pid}";
                throw new SubcoreException(
                    $"The game in profile '{profile.Name}' (process {pid}) is still there after it was killed. Check what it is doing with: {inspectCmd}");
            }
        }

        new RuntimeSessionStore(profile.Host).ClearGame(profile.Name, pid);

        return crashed
            ? new StopResult(StopOutcome.Crashed, FindReport(profile), killed)
            : new StopResult(killed ? StopOutcome.Forced : StopOutcome.Normal, null);

        // Asks for the lock, not for the process. An ended game is a zombie while its starter runs.
        bool HasEnded() => profile.GamePid != pid;

        // Only an unhandled exception is logged. A crash in native code just starts the handler.
        bool HasCrashed() => GameProcesses.Find(profile).HandlingCrash || LogHasCrash(profile, pid) || FindReport(profile) is not null;
    }

    /// <summary>The report of a crash since a game was last started in this profile, if there is one.</summary>
    internal static string? FindReport(TestProfile profile)
    {
        // The lock file was last written when the game started.
        var started = File.GetLastWriteTimeUtc(profile.LockFile);
        // An unfinished report ends in .zip.tmp.
        var folder = new DirectoryInfo(Path.Combine(profile.DataFolder, "Crashes"));
        return !folder.Exists ? null : folder.GetFiles("*.zip")
            .Where(file => file.LastWriteTimeUtc >= started)
            .MaxBy(file => file.LastWriteTimeUtc)?.FullName;
    }

    /// <summary>The game's process id, or null when the profile is free.</summary>
    private static int? WaitForGame(TestProfile profile, TimeSpan limit)
    {
        // Between taking the lock and starting the game there is no process id, or only an old one.
        int? pid = null;
        if (!WaitUntil(() => (pid = profile.GamePid) is null ? !profile.InUse : GameProcesses.Find(profile).Any, limit))
            throw new SubcoreException(
                $"Profile '{profile.Name}' is in use, but no game is running in it. Another Subcore command may be about to start one. Try again in a moment.");
        return pid;
    }

    private static bool LogHasCrash(TestProfile profile, int pid)
    {
        // An earlier game can have had the same process id. The lock file was written when this one started.
        var log = profile.PlayerLog;
        if (!File.Exists(log) || File.GetLastWriteTimeUtc(log) < File.GetLastWriteTimeUtc(profile.LockFile))
            return false;

        // The game has the log open for writing.
        using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

        // The header ends at the first empty line. Without this pid in it, the log is from an earlier game.
        var isCurrent = false;
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            if (IsCurrentProcessLine(line, pid))
                isCurrent = true;
        }

        while (isCurrent && reader.ReadLine() is { } line)
        {
            if (line.EndsWith(" CRIT [Crash] === CRASH ===", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool IsCurrentProcessLine(string line, int pid)
    {
        if (!line.StartsWith("Process:", StringComparison.Ordinal))
            return false;

        if (line.EndsWith($" pid {pid}", StringComparison.Ordinal))
            return true;

        var markerIndex = line.LastIndexOf(" pid ", StringComparison.Ordinal);
        if (markerIndex < 0)
            return false;

        var pidSpan = line.AsSpan(markerIndex + 5).Trim();
        return int.TryParse(pidSpan, CultureInfo.InvariantCulture, out var loggedPid)
            && GameProcesses.IsInProcessGroup(loggedPid, pid);
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > limit)
                return false;
            Thread.Sleep(50);
        }

        return true;
    }
}
