namespace Subcore.Core;

internal static class PathHelpers
{
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string NormalizeSlashes(string path) =>
        path.Replace('\\', '/');

    public static bool IsPathWithinRoot(string root, string candidate, bool allowEqual = false)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate))
            return false;

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        if (string.Equals(fullRoot, fullCandidate, PathComparison))
            return allowEqual;

        var rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(rootPrefix, PathComparison);
    }

    public static string ToRelativeOrOriginal(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path))
            return path;

        try
        {
            if (!IsPathWithinRoot(root, path, allowEqual: true))
                return path;

            return NormalizeSlashes(Path.GetRelativePath(root, path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
