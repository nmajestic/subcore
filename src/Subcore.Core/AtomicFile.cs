using System.Text;

namespace Subcore.Core;

internal static class AtomicFile
{
    public static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static void WriteText(string path, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        WriteWithRetry(path, tmp => File.WriteAllText(tmp, content, Utf8NoBom));
    }

    public static void WriteBytes(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);
        WriteWithRetry(path, tmp => File.WriteAllBytes(tmp, bytes));
    }

    public static bool IsReparsePoint(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(path);
        if (string.IsNullOrEmpty(normalized))
            return false;

        try
        {
            var info = new FileInfo(normalized);
            if (info.LinkTarget is not null)
                return true;

            var attrs = File.GetAttributes(normalized);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void DeleteDirectoryClearingReadOnly(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(path);
        if (string.IsNullOrEmpty(normalized))
            return;

        var isReparse = IsReparsePoint(normalized);
        if (!isReparse && !Directory.Exists(normalized))
            return;

        if (isReparse)
        {
            ClearReadOnly(normalized);
            Directory.Delete(normalized, recursive: false);
            return;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        foreach (var entry in Directory.EnumerateFileSystemEntries(normalized, "*", options))
            ClearReadOnly(entry);

        ClearReadOnly(normalized);
        Directory.Delete(normalized, recursive: true);
    }

    private static void ClearReadOnly(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void WriteWithRetry(string path, Action<string> writeTemp)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            writeTemp(tmp);
            MoveWithRetry(tmp, path);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch
            {
            }

            throw;
        }
    }

    private static void MoveWithRetry(string sourcePath, string destinationPath)
    {
        const int maxMoveAttempts = 5;
        var retryTransient = OperatingSystem.IsWindows();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (retryTransient && ex is IOException or UnauthorizedAccessException && attempt < maxMoveAttempts)
            {
                Thread.Sleep(15);
            }
        }
    }
}
