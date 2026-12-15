using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Subcore.Core;

/// <summary>
/// Cross-process file and folder locks. On Unix, uses <c>flock</c> (which also locks folders and
/// transfers across exec). On Windows, uses <see cref="File.OpenHandle"/> sharing modes.
/// </summary>
internal static class FileLock
{
    private const int ReadWrite = 0x2, Create = 0x40, CloseOnExec = 0x80000;
    private const int Exclusive = 2, NonBlocking = 4;
    private const int WouldBlock = 11;

    /// <summary>Locks a folder, after waiting for whoever has it.</summary>
    public static SafeFileHandle WaitForFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
            return WaitForWindowsFile(WindowsFolderLockPath(folder));

        var handle = Open(folder, CloseOnExec);
        if (flock(handle, Exclusive) == 0)
            return handle;
        throw Failure(handle, "lock", folder);
    }

    /// <summary>Creates the file if needed and waits for an exclusive lock on it.</summary>
    public static SafeFileHandle WaitForFile(string file)
    {
        if (OperatingSystem.IsWindows())
            return WaitForWindowsFile(file);

        var handle = Open(file, ReadWrite | Create | CloseOnExec);
        if (flock(handle, Exclusive) == 0)
            return handle;
        throw Failure(handle, "lock", file);
    }

    /// <summary>Creates the file if needed. <paramref name="locked"/> is false when someone else has the lock.</summary>
    public static SafeFileHandle OpenFile(string file, out bool locked)
    {
        if (OperatingSystem.IsWindows())
            return OpenWindowsFile(file, out locked);

        var handle = Open(file, ReadWrite | Create | CloseOnExec);
        locked = flock(handle, Exclusive | NonBlocking) == 0;
        if (locked || Marshal.GetLastPInvokeError() == WouldBlock)
            return handle;
        throw Failure(handle, "lock", file);
    }

    private static string WindowsFolderLockPath(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16];
        return Path.Combine(Path.GetTempPath(), $"subcore-dir-{hash}.lock");
    }

    private static SafeFileHandle WaitForWindowsFile(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        while (true)
        {
            try
            {
                return File.OpenHandle(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Thread.Sleep(15);
            }
        }
    }

    private static SafeFileHandle OpenWindowsFile(string file, out bool locked)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        try
        {
            var handle = File.OpenHandle(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            locked = true;
            return handle;
        }
        catch (IOException)
        {
            locked = false;
            return File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
    }

    private static SafeFileHandle Open(string path, int flags)
    {
        const int ownerReadWrite = 0x180; // 0600
        var handle = open(path, flags, ownerReadWrite);
        return handle.IsInvalid ? throw Failure(handle, "open", path) : handle;
    }

    private static IOException Failure(SafeFileHandle handle, string action, string path)
    {
        var error = Marshal.GetLastPInvokeErrorMessage();
        handle.Dispose();
        return new IOException($"Could not {action} {path}: {error}");
    }

    [DllImport("libc", SetLastError = true)]
    private static extern SafeFileHandle open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int flock(SafeFileHandle handle, int operation);
}
