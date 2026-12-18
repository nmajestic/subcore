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
        if (string.IsNullOrEmpty(normalized) || !Directory.Exists(normalized))
            return;

        if (IsReparsePoint(normalized))
        {
            Directory.Delete(normalized, recursive: false);
            return;
        }

        ClearReadOnlyRecursive(normalized);
        Directory.Delete(normalized, recursive: true);
    }

    private static void ClearReadOnlyRecursive(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            try
            {
                var attrs = File.GetAttributes(file);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(dir))
        {
            if (IsReparsePoint(subDir))
                continue;

            try
            {
                var attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(subDir, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            ClearReadOnlyRecursive(subDir);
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
