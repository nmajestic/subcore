using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Subcore.Core.Launch;

/// <summary>
/// The live processes of the game in one profile: the game itself, and the crash handlers it starts.
/// They are the ones that were started with the profile as <c>XDG_CONFIG_HOME</c> and that hold its
/// lock. A process id alone is not enough, because the system gives it out again.
/// </summary>
internal sealed class GameProcesses
{
    public const int Terminate = 15, Kill = 9;

    private readonly List<int> _ids;

    private GameProcesses(List<int> ids) => _ids = ids;

    public bool Any => _ids.Count > 0;

    /// <summary>
    /// Whether a crash report is being written. <c>createdump</c> runs in the game's process group, and
    /// <c>Waylith.CrashHandler</c> outlives the game in a group of its own.
    /// </summary>
    // On Linux, the system cuts process names off after 15 characters.
    public bool HandlingCrash => OperatingSystem.IsWindows()
        ? _ids.Any(IsWindowsCrashHandler)
        : _ids.Any(id => Read(id, "comm").TrimEnd('\n') is "createdump" or "Waylith.CrashHa");

    public static GameProcesses Find(TestProfile profile)
    {
        if (!File.Exists(profile.LockFile))
            return new([]);

        if (OperatingSystem.IsWindows())
            return FindWindows(profile);

        // Links in /proc have the real path, so get that of the lock file in the same way.
        using var file = FileLock.OpenFile(profile.LockFile, out _);
        var lockFile = new FileInfo($"/proc/self/fd/{file.DangerousGetHandle()}").LinkTarget;

        List<int> ids = [.. Directory.EnumerateDirectories("/proc")
            .Select(folder => int.TryParse(Path.GetFileName(folder), CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 1 && id != Environment.ProcessId)
            .Where(id => Read(id, "environ").Split('\0').Contains($"XDG_CONFIG_HOME={profile.Root}") && HasOpen(id, lockFile))];
        if (profile.GamePid is { } game && !ids.Contains(game) && IsSealed(game) && StartedBefore(game, File.GetLastWriteTimeUtc(profile.LockFile)))
            ids.Add(game);
        return new(ids);
    }

    /// <summary>Returns whether a Windows process with <paramref name="pid"/> is still running for <paramref name="lockFile"/>.</summary>
    internal static bool IsAliveForProfile(int pid, string lockFile)
    {
        if (pid <= 0 || !File.Exists(lockFile))
            return false;

        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
                return false;
            return process.StartTime.ToUniversalTime() <= File.GetLastWriteTimeUtc(lockFile).AddSeconds(2);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Sends a signal (or Windows close/kill equivalent) to the processes.</summary>
    public void Signal(int signal)
    {
        if (OperatingSystem.IsWindows())
        {
            SignalWindows(signal);
            return;
        }

        foreach (var group in _ids.Select(getpgid).Where(group => group > 1 && group != getpgid(0)).Distinct().ToList())
            _ = kill(-group, signal); // Fails when the group has just ended, which is fine.
    }

    /// <summary>Whether <paramref name="processId"/> currently belongs to process group <paramref name="groupId"/>.</summary>
    public static bool IsInProcessGroup(int processId, int groupId) =>
        !OperatingSystem.IsWindows() && processId > 0 && groupId > 0 && getpgid(processId) == groupId;

    private static GameProcesses FindWindows(TestProfile profile)
    {
        List<int> ids = [];
        if (profile.GamePid is { } pid && IsAliveForProfile(pid, profile.LockFile))
            ids.Add(pid);
        return new(ids);
    }

    private void SignalWindows(int signal)
    {
        foreach (var id in _ids)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                if (process.HasExited)
                    continue;

                if (signal == Terminate)
                {
                    if (!process.CloseMainWindow())
                        process.Kill(entireProcessTree: true);
                }
                else
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process already ended.
            }
        }
    }

    private static bool IsWindowsCrashHandler(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited && process.ProcessName is "createdump" or "Waylith.CrashHandler" or "UnityCrashHandler64";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the system hides what the process has open. It does that to the game once a crash dump
    /// was made, and the game can survive that.
    /// </summary>
    private static bool IsSealed(int id)
    {
        try
        {
            File.OpenHandle($"/proc/{id}/environ").Dispose();
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e is UnauthorizedAccessException;
        }
    }

    /// <summary>
    /// The lock file is written right after the game starts, so a process that got the game's id later
    /// is younger than the file.
    /// </summary>
    private static bool StartedBefore(int id, DateTime written)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime.ToUniversalTime() <= written.AddSeconds(1);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // It has ended.
        }
    }

    private static bool HasOpen(int id, string? file)
    {
        try
        {
            return new DirectoryInfo($"/proc/{id}/fd").EnumerateFileSystemInfos().Any(link => link.LinkTarget == file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Empty when the process has ended, or belongs to someone else.</summary>
    private static string Read(int id, string file)
    {
        try
        {
            return File.ReadAllText($"/proc/{id}/{file}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    [DllImport("libc")]
    private static extern int kill(int pid, int signal);

    [DllImport("libc")]
    private static extern int getpgid(int pid);
}
