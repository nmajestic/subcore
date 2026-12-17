namespace Subcore.Core.Hosts;

internal static class RelativePathHelpers
{
    public static string NormalizeRel(string rel) => rel.Replace('\\', '/').TrimEnd('/');

    public static void AddDirAndParents(HashSet<string> set, string relDir)
    {
        var current = NormalizeRel(relDir);
        while (!string.IsNullOrEmpty(current) && current != ".")
        {
            set.Add(current);
            current = Path.GetDirectoryName(current)?.Replace('\\', '/') ?? string.Empty;
        }
    }
}
