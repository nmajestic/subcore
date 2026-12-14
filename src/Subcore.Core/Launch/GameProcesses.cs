using System.Globalization;
using System.Runtime.InteropServices;

namespace Subcore.Core.Launch;

/// <summary>
/// The live processes of the game in one profile: the game itself, and the crash handlers it starts.
/// They are the ones that were started with the profile as <c>XDG_CONFIG_HOME</c> and that hold its
/// lock. Process ids alone are not enough, because the system gives them out again.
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
    // The system cuts process names off after 15 characters.
    public bool HandlingCrash => _ids.Any(id => Read(id, "comm").TrimEnd('\n') is "createdump" or "Waylith.CrashHa");

    public static GameProcesses Find(TestProfile profile)
    {
        if (!File.Exists(profile.LockFile))
            return new([]);

        // Links in /proc have the real path, so get that of the lock file in the same way.
        using var file = FileLock.OpenFile(profile.LockFile, out _);
        var lockFile = new FileInfo($"/proc/self/fd/{file.DangerousGetHandle()}").LinkTarget;

        return new([.. Directory.EnumerateDirectories("/proc")
            .Select(folder => int.TryParse(Path.GetFileName(folder), CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 1 && id != Environment.ProcessId)
            .Where(id => Read(id, "environ").Split('\0').Contains($"XDG_CONFIG_HOME={profile.Root}") && HasOpen(id, lockFile))]);
    }

    /// <summary>Sends a signal to the process groups these processes are in.</summary>
    public void Signal(int signal)
    {
        foreach (var group in _ids.Select(getpgid).Where(group => group > 1 && group != getpgid(0)).Distinct().ToList())
            _ = kill(-group, signal); // Fails when the group has just ended, which is fine.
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
