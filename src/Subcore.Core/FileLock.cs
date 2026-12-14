using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Subcore.Core;

/// <summary>
/// <c>flock</c> locks. The kernel releases one when the last descriptor for it is closed, so a lock
/// never outlives the processes that hold it. .NET's own file locks do not fit: they cannot lock a
/// folder, and closing one unlocks the file for every process that shares it.
/// </summary>
internal static class FileLock
{
    private const int ReadWrite = 0x2, Create = 0x40, CloseOnExec = 0x80000;
    private const int Exclusive = 2, NonBlocking = 4;
    private const int WouldBlock = 11;

    /// <summary>Locks a folder, after waiting for whoever has it.</summary>
    public static SafeFileHandle WaitForFolder(string folder)
    {
        var handle = Open(folder, CloseOnExec);
        if (flock(handle, Exclusive) == 0)
            return handle;
        throw Failure(handle, "lock", folder);
    }

    /// <summary>Creates the file if needed and waits for an exclusive <c>flock</c> on it.</summary>
    public static SafeFileHandle WaitForFile(string file)
    {
        var handle = Open(file, ReadWrite | Create | CloseOnExec);
        if (flock(handle, Exclusive) == 0)
            return handle;
        throw Failure(handle, "lock", file);
    }

    /// <summary>Creates the file if needed. <paramref name="locked"/> is false when someone else has the lock.</summary>
    public static SafeFileHandle OpenFile(string file, out bool locked)
    {
        var handle = Open(file, ReadWrite | Create | CloseOnExec);
        locked = flock(handle, Exclusive | NonBlocking) == 0;
        if (locked || Marshal.GetLastPInvokeError() == WouldBlock)
            return handle;
        throw Failure(handle, "lock", file);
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
