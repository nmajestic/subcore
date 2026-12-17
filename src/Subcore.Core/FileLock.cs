using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Subcore.Core;

/// <summary>
/// Cross-process file and folder locks. On Unix, uses <c>flock</c> (which also locks folders and
/// transfers across exec). On Windows, uses <see cref="File.OpenHandle"/> sharing modes.
/// </summary>
public static class FileLock
{
    private const int ReadWrite = 0x2, Create = 0x40, CloseOnExec = 0x80000;
    private const int Exclusive = 2, NonBlocking = 4;
    private const int Interrupted = 4;
    private const int WouldBlock = 11;
    private const int ErrorSharingViolation = 0x20;
    private const int ErrorLockViolation = 0x21;
    private const int RetryDelayMs = 15;

    /// <summary>
    /// Default upper bound for blocking lock acquisition. Long enough for full index/decompile builds
    /// and large mod deployments, while preventing an unbounded hang if a lock holder stalls.
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    public static SafeFileHandle WaitForFolder(
        string folder,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveTimeout = ResolveTimeout(timeout);
        if (OperatingSystem.IsWindows())
        {
            var lockPath = WindowsFolderLockPath(folder);
            return WaitForWindowsFile(lockPath, effectiveTimeout, cancellationToken, displayPath: $"{folder} ({lockPath})");
        }

        var handle = Open(folder, CloseOnExec);
        return WaitForUnixLock(handle, folder, effectiveTimeout, cancellationToken);
    }

    public static SafeFileHandle WaitForFile(
        string file,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveTimeout = ResolveTimeout(timeout);
        if (OperatingSystem.IsWindows())
            return WaitForWindowsFile(file, effectiveTimeout, cancellationToken);

        var handle = Open(file, ReadWrite | Create | CloseOnExec);
        return WaitForUnixLock(handle, file, effectiveTimeout, cancellationToken);
    }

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

    /// <summary>
    /// Returns true only for transient Windows sharing/lock violations
    /// (<c>ERROR_SHARING_VIOLATION</c> 0x20 and <c>ERROR_LOCK_VIOLATION</c> 0x21).
    /// </summary>
    public static bool IsWindowsSharingOrLockViolation(IOException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var win32Code = ex.HResult & 0xFFFF;
        return win32Code is ErrorSharingViolation or ErrorLockViolation;
    }

    public static SafeFileHandle AcquireWithRetry(
        string lockPath,
        Func<SafeFileHandle> openAttempt,
        Func<IOException, bool> shouldRetry,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openAttempt);
        ArgumentNullException.ThrowIfNull(shouldRetry);

        var effectiveTimeout = ResolveTimeout(timeout);
        var sw = Stopwatch.StartNew();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return openAttempt();
            }
            catch (IOException ex) when (shouldRetry(ex))
            {
                if (effectiveTimeout != Timeout.InfiniteTimeSpan && sw.Elapsed >= effectiveTimeout)
                    throw TimeoutFailure(lockPath, effectiveTimeout);

                WaitBeforeRetry(sw, effectiveTimeout, cancellationToken);
            }
        }
    }

    private static string WindowsFolderLockPath(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16];
        return Path.Combine(Path.GetTempPath(), $"subcore-dir-{hash}.lock");
    }

    private static SafeFileHandle WaitForWindowsFile(
        string file,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        string? displayPath = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        return AcquireWithRetry(
            displayPath ?? file,
            () => File.OpenHandle(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None),
            IsWindowsSharingOrLockViolation,
            timeout,
            cancellationToken);
    }

    private static SafeFileHandle WaitForUnixLock(
        SafeFileHandle handle,
        string path,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (flock(handle, Exclusive | NonBlocking) == 0)
                    return handle;

                var err = Marshal.GetLastPInvokeError();
                if (err != WouldBlock && err != Interrupted)
                    throw Failure(handle, "lock", path);

                if (timeout != Timeout.InfiniteTimeSpan && sw.Elapsed >= timeout)
                    throw TimeoutFailure(path, timeout);

                WaitBeforeRetry(sw, timeout, cancellationToken);
            }
        }
        catch
        {
            handle.Dispose();
            throw;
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
        catch (IOException ex) when (IsWindowsSharingOrLockViolation(ex))
        {
            locked = false;
            return File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
    }

    private static TimeSpan ResolveTimeout(TimeSpan? timeout)
    {
        var value = timeout ?? DefaultTimeout;
        if (value < TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(timeout), value, "Lock timeout must be non-negative or Timeout.InfiniteTimeSpan.");
        return value;
    }

    private static void WaitBeforeRetry(Stopwatch elapsed, TimeSpan timeout, CancellationToken cancellationToken)
    {
        int delayMs;
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            delayMs = RetryDelayMs;
        }
        else
        {
            var remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
                return;

            delayMs = (int)Math.Min(RetryDelayMs, Math.Max(1, Math.Ceiling(remaining.TotalMilliseconds)));
        }

        if (cancellationToken.CanBeCanceled)
        {
            if (cancellationToken.WaitHandle.WaitOne(delayMs))
                cancellationToken.ThrowIfCancellationRequested();
        }
        else
        {
            Thread.Sleep(delayMs);
        }
    }

    private static SubcoreException TimeoutFailure(string path, TimeSpan timeout)
    {
        var duration = timeout < TimeSpan.FromSeconds(1)
            ? string.Create(CultureInfo.InvariantCulture, $"{timeout.TotalMilliseconds:0}ms")
            : string.Create(CultureInfo.InvariantCulture, $"{timeout.TotalSeconds:0.#}s");
        return new SubcoreException($"Timed out after {duration} waiting for lock '{path}'.");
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
