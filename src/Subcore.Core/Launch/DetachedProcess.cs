using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Subcore.Core.Launch;

/// <summary>
/// Starts a program that keeps running after Subcore exits, and on Unix shares one open file with it.
/// On Windows, uses <see cref="Process"/> with <see cref="ProcessStartInfo.CreateNoWindow"/>.
/// </summary>
internal static class DetachedProcess
{
    private const short ResetSignals = 0x04, ResetSignalMask = 0x08, NewSession = 0x80;
    private const int ReadWrite = 0x2;
    private const int SharedDescriptor = 3;

    // Larger than the C library's structs, which it treats as opaque.
    private const int StructSize = 1024;

    private const int DoNotWait = 1;

    private static readonly List<int> Started = [];

    /// <summary>
    /// Returns the process id (and on Unix, the id of the program's own process group). The program
    /// gets no input, its output is dropped, and on Unix the only other file it has open is
    /// <paramref name="shared"/>. While Subcore is still running, a program that has ended stays
    /// behind as a zombie until the next one is started, so a process id that exists does not mean the program is still alive.
    /// </summary>
    /// <param name="environment">Variables to set on top of Subcore's own.</param>
    public static int Start(
        string file,
        IEnumerable<string> args,
        string workingDir,
        IReadOnlyDictionary<string, string> environment,
        SafeFileHandle shared)
    {
        if (OperatingSystem.IsWindows())
            return StartWindows(file, args, workingDir, environment);

        var variables = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value);
        foreach (var (name, value) in environment)
            variables[name] = value;

        byte[] actions = new byte[StructSize], attributes = new byte[StructSize], signals = new byte[StructSize];
        Check(posix_spawn_file_actions_init(actions));
        Check(posix_spawnattr_init(attributes));
        try
        {
            for (var standard = 0; standard < SharedDescriptor; standard++)
                Check(posix_spawn_file_actions_addopen(actions, standard, "/dev/null", ReadWrite, 0));
            Check(posix_spawn_file_actions_adddup2(actions, shared, SharedDescriptor));
            Check(posix_spawn_file_actions_addclosefrom_np(actions, SharedDescriptor + 1));
            Check(posix_spawn_file_actions_addchdir_np(actions, workingDir));

            // The .NET runtime ignores some signals, and a child would go on ignoring them.
            _ = sigfillset(signals);
            Check(posix_spawnattr_setsigdefault(attributes, signals));
            Check(posix_spawnattr_setflags(attributes, ResetSignals | ResetSignalMask | NewSession));

            string?[] argv = [file, .. args, null];
            string?[] envp = [.. variables.Select(variable => $"{variable.Key}={variable.Value}"), null];
            lock (Started)
            {
                Started.RemoveAll(ended => waitpid(ended, IntPtr.Zero, DoNotWait) != 0);
                Check(posix_spawn(out var pid, file, actions, attributes, argv, envp));
                Started.Add(pid);
                return pid;
            }
        }
        finally
        {
            _ = posix_spawn_file_actions_destroy(actions);
            _ = posix_spawnattr_destroy(attributes);
            GC.KeepAlive(shared);
        }

        void Check(int error)
        {
            if (error != 0)
                throw new SubcoreException($"Could not start {file} in {workingDir}: {Marshal.GetPInvokeErrorMessage(error)}.");
        }
    }

    private static int StartWindows(
        string file,
        IEnumerable<string> args,
        string workingDir,
        IReadOnlyDictionary<string, string> environment)
    {
        var argList = args.ToList();
        var startInfo = new ProcessStartInfo(file)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = argList.Contains("-NoWindow", StringComparer.OrdinalIgnoreCase),
        };
        foreach (var arg in argList)
            startInfo.ArgumentList.Add(arg);
        foreach (var (name, value) in environment)
            startInfo.Environment[name] = value;

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new SubcoreException($"Could not start {file} in {workingDir}.");
            return process.Id;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            throw new SubcoreException($"Could not start {file} in {workingDir}: {ex.Message}.");
        }
    }

    // .NET has no UTF-8 type for strings in an array, but LPStr is UTF-8 on Linux.
    [DllImport("libc")]
    private static extern int posix_spawn(
        out int pid,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        byte[] actions,
        byte[] attributes,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] argv,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] envp);

    [DllImport("libc")]
    private static extern int waitpid(int pid, IntPtr status, int options);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_init([In, Out] byte[] actions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_destroy([In, Out] byte[] actions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addopen(
        [In, Out] byte[] actions, int descriptor, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mode);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_adddup2([In, Out] byte[] actions, SafeFileHandle from, int to);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addclosefrom_np([In, Out] byte[] actions, int from);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addchdir_np(
        [In, Out] byte[] actions, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("libc")]
    private static extern int posix_spawnattr_init([In, Out] byte[] attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_destroy([In, Out] byte[] attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setflags([In, Out] byte[] attributes, short flags);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setsigdefault([In, Out] byte[] attributes, byte[] signals);

    [DllImport("libc")]
    private static extern int sigfillset([In, Out] byte[] signals);
}
